using System.Globalization;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;

namespace Meitou.Game.Ui;

/// <summary>
/// The war and peace rows of the Clan tab (<see cref="ClanSection"/>; docs/simulation.md "War and peace", <b>Engine</b>): each other human
/// faction with its treaty and the one button it allows: Declare war (pressed twice, as it cannot be undone alone; "Leaders only" for a member),
/// Offer peace, Withdraw offer, or Accept peace and Decline for an offer made to the viewer's faction; with mutual war the same for war (Declare war
/// back and Decline, Withdraw war), and Get dropped for each of the viewer's characters a faction not at war with it carries. It reads the snapshot
/// (<see cref="WorldSnapshot.HumanFactions"/>, <see cref="WorldSnapshot.Treaties"/>, <see cref="SeatView.PeaceOffers"/>) and sends
/// <see cref="DiplomacyCommand"/>s and <see cref="ReleaseCarriedCommand"/>s.
/// </summary>
sealed class DiplomacySection(PlayerInterface player)
{
    #region Rows

    /// <summary>
    /// The most other factions listed (of those the search matches).
    /// </summary>
    const int MaxFactions = 8;

    /// <summary>
    /// The faction a first Declare war press named (its button then asks to confirm); -1 for none.
    /// </summary>
    int _armedWar = -1;

    /// <summary>
    /// What the search box holds: the factions listed are those whose name, or one of whose players' names, contains it.
    /// </summary>
    internal string Search { get; set; } = "";

    /// <summary>
    /// The rows under their heading, each action prefixed by <paramref name="prefix"/>: the search box's line, then the factions it matches, those at
    /// war with the viewer's first, then by name, at most <see cref="MaxFactions"/> and a line saying how many more match; none while there is no
    /// other human faction. <paramref name="searchLine"/> is the search box's line, -1 with no rows.
    /// </summary>
    internal List<PlayerInterface.HudLine> Lines(WorldSnapshot snapshot, string prefix, string boxLabel, out int searchLine)
    {
        var lines = new List<PlayerInterface.HudLine>();
        searchLine = -1;
        int own = snapshot.Viewer.Faction;
        var others = snapshot.HumanFactions.Where(f => f.Index != own).Select(f => f.Index).ToList();
        if (others.Count == 0) return lines;

        lines.Add(new(Loc.Tr("---War and peace---"), "", PlayerInterface.GreyColour));
        AddPvpZone(lines, snapshot);
        searchLine = lines.Count;
        lines.Add(new(boxLabel, ""));
        AddMatches(lines, snapshot, others, prefix, boxLabel);
        AddCarried(lines, snapshot, prefix);

        return lines;
    }

    /// <summary>
    /// The server's PvP zone, when it has one (<see cref="Meitou.Simulation.Session.WorldRules.PvpZone"/>).
    /// </summary>
    static void AddPvpZone(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        if (snapshot.Rules.PvpZone is not { Length: > 0 } zone) return;

        string tooltip = Loc.Tr("Characters standing in the PvP zone may attack and rob each other without a war, and doing so starts none.");
        lines.Add(new(Loc.Tr("PvP zone: {1}", zone), "", PlayerInterface.GreyColour, Tooltip: tooltip));
        lines.Add(new(Loc.Tr("PvP and stealing are always on there."), "", PlayerInterface.GreyColour, Tooltip: tooltip));
    }

    /// <summary>
    /// The rows of the factions of <paramref name="others"/> the search matches, at war first, then by name; a line when none matches or more than
    /// <see cref="MaxFactions"/> do.
    /// </summary>
    void AddMatches(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, List<int> others, string prefix, string boxLabel)
    {
        int own = snapshot.Viewer.Faction;
        var matches = others
            .Where(f => Matches(snapshot, f))
            .OrderBy(f => TreatyOrder(TreatyOf(snapshot, own, f)))
            .ThenBy(f => player.ShownFactionName(f) ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (int other in matches.Take(MaxFactions)) AddFaction(lines, snapshot, other, prefix, boxLabel);

        if (matches.Count == 0) lines.Add(new(Loc.Tr("No faction matches the search."), "", PlayerInterface.GreyColour));
        else if (matches.Count > MaxFactions)
            lines.Add(new(Loc.Tr("{1} more: search to find them.", matches.Count - MaxFactions), "", PlayerInterface.GreyColour));
    }

    /// <summary>
    /// Whether faction <paramref name="faction"/>'s name, or the name of one of its players, contains the search text (any, when it is empty).
    /// </summary>
    bool Matches(WorldSnapshot snapshot, int faction) =>
        ClanSection.Matches(Search, player.ShownFactionName(faction) ?? "")
        || snapshot.Players.Any(p => p.Faction == faction && ClanSection.Matches(Search, p.Name));

    /// <summary>
    /// The row of faction <paramref name="other"/>: its name and treaty with the button its state allows, and Decline under an offer made to the
    /// viewer.
    /// </summary>
    void AddFaction(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string prefix, string boxLabel)
    {
        var treaty = TreatyOf(snapshot, snapshot.Viewer.Faction, other);
        string label = (player.ShownFactionName(other) ?? "") + " | " + (treaty == FactionTreaty.War ? Loc.Tr("At war") : TreatyName(treaty));
        string number = other.ToString(CultureInfo.InvariantCulture);
        if (treaty == FactionTreaty.War) AddAtWar(lines, snapshot, other, label, prefix + "{0}:" + number, boxLabel);
        else if (treaty == FactionTreaty.Allied) AddAllied(lines, snapshot, other, label, prefix + "{0}:" + number, boxLabel);
        else AddNeutral(lines, snapshot, other, label, prefix + "{0}:" + number, boxLabel);
    }

    /// <summary>
    /// Sort rank for treaties: at war first, then allied, then neutral.
    /// </summary>
    static int TreatyOrder(FactionTreaty treaty) => treaty switch
    {
        FactionTreaty.War => 0,
        FactionTreaty.Allied => 1,
        _ => 2,
    };

    /// <summary>
    /// The buttons of an allied player faction: Break alliance (and Declare war for leaders).
    /// </summary>
    void AddAllied(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string label, string action, string boxLabel)
    {
        if (!ClanSection.LeadsFaction(snapshot))
        {
            lines.Add(new(label, Loc.Tr("Leaders only"), ValueColour: PlayerInterface.GreyColour,
                Tooltip: Loc.Tr("Only your faction's leaders can end an alliance.")));
            return;
        }

        lines.Add(new(label, Loc.Tr("Break alliance"), Action: Verb(action, "alliance-break"), ButtonWidth: 0.3f,
            Tooltip: Loc.Tr("End your alliance with this faction and return to neutral.")));
        AddWarRow(lines, snapshot, other, boxLabel, action, boxLabel, offeredWar: false);
    }

    /// <summary>
    /// The buttons of a neutral player faction: alliance offer/accept/withdraw/decline alongside war declaration controls.
    /// </summary>
    void AddNeutral(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string label, string action, string boxLabel)
    {
        int own = snapshot.Viewer.Faction;
        if (Offered(snapshot, own, other, war: true))
        {
            lines.Add(new(label, Loc.Tr("Withdraw war"), Action: Verb(action, "peace-withdraw"), ButtonWidth: 0.3f));
            return;
        }

        bool offeredWar = Offered(snapshot, other, own, war: true);
        if (offeredWar)
        {
            AddWarRow(lines, snapshot, other, label, action, boxLabel, offeredWar: true);
            return;
        }

        if (OfferedAlliance(snapshot, other, own))
        {
            lines.Add(new(label, Loc.Tr("Accept alliance"), Action: Verb(action, "alliance"), ButtonWidth: 0.3f,
                Tooltip: Loc.Tr("Accept this faction's alliance offer. Allies share allied outpost visibility and allied map pins.")));
            lines.Add(new(boxLabel, Loc.Tr("Decline"), Action: Verb(action, "peace-decline"), ButtonWidth: 0.3f));
        }
        else if (OfferedAlliance(snapshot, own, other))
        {
            lines.Add(new(label, Loc.Tr("Withdraw alliance"), Action: Verb(action, "peace-withdraw"), ButtonWidth: 0.3f));
        }
        else
        {
            lines.Add(new(label, Loc.Tr("Offer alliance"), Action: Verb(action, "alliance"), ButtonWidth: 0.3f,
                Tooltip: Loc.Tr("Offer an alliance to this faction. Both sides must accept.")));
        }

        if (ClanSection.LeadsFaction(snapshot)) AddWarRow(lines, snapshot, other, boxLabel, action, boxLabel, offeredWar: false);
    }

    /// <summary>
    /// Adds a Declare war (or Declare war back + Decline) row for <paramref name="other"/>.
    /// </summary>
    void AddWarRow(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string rowLabel, string action, string boxLabel,
        bool offeredWar)
    {
        if (!ClanSection.LeadsFaction(snapshot))
        {
            lines.Add(new(rowLabel, Loc.Tr("Leaders only"), ValueColour: PlayerInterface.GreyColour, Tooltip: Leadership.WarRefusal()));
            if (offeredWar) lines.Add(new(boxLabel, Loc.Tr("Decline"), Action: Verb(action, "peace-decline"), ButtonWidth: 0.3f));
            return;
        }

        string caption = _armedWar == other
            ? Loc.Tr("Confirm war")
            : offeredWar
                ? Loc.Tr("Declare war back")
                : Loc.Tr("Declare war");
        string tooltip = snapshot.Rules.MutualWar
            ? Loc.Tr("Declare war on this faction. The war starts when they declare it too.")
            : Loc.Tr("Declare war on this faction. Peace needs both sides to agree.");
        lines.Add(new(rowLabel, caption, Action: Verb(action, "war"), ButtonWidth: 0.3f, Tooltip: tooltip));
        if (offeredWar) lines.Add(new(boxLabel, Loc.Tr("Decline"), Action: Verb(action, "peace-decline"), ButtonWidth: 0.3f));
    }

    /// <summary>
    /// The button of a faction the viewer's is at war with: Accept peace and Decline under its offer, Withdraw offer for the viewer's own, else
    /// Offer peace. <paramref name="action"/> is the action with <c>{0}</c> for the verb.
    /// </summary>
    static void AddAtWar(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string label, string action, string boxLabel)
    {
        int own = snapshot.Viewer.Faction;
        if (Offered(snapshot, other, own, war: false))
        {
            lines.Add(new(label, Loc.Tr("Accept peace"), Action: Verb(action, "peace"), ButtonWidth: 0.3f));
            lines.Add(new(boxLabel, Loc.Tr("Decline"), Action: Verb(action, "peace-decline"), ButtonWidth: 0.3f));
        }
        else if (Offered(snapshot, own, other, war: false))
            lines.Add(new(label, Loc.Tr("Withdraw offer"), Action: Verb(action, "peace-withdraw"), ButtonWidth: 0.3f));
        else
            lines.Add(new(label, Loc.Tr("Offer peace"), Action: Verb(action, "peace"), ButtonWidth: 0.3f));
    }

    /// <summary>
    /// <paramref name="action"/> with <paramref name="verb"/> in place of its <c>{0}</c>.
    /// </summary>
    static string Verb(string action, string verb) => action.Replace("{0}", verb, StringComparison.Ordinal);

    /// <summary>
    /// Whether faction <paramref name="from"/> has an open offer of war (<paramref name="war"/>) or peace to <paramref name="to"/>.
    /// </summary>
    static bool Offered(WorldSnapshot snapshot, int from, int to, bool war) =>
        snapshot.Viewer.PeaceOffers.Any(o => o.From == from && o.To == to && !o.Alliance && o.War == war && o.Expires > snapshot.Tick);

    /// <summary>
    /// Whether faction <paramref name="from"/> has an open alliance offer to <paramref name="to"/>.
    /// </summary>
    static bool OfferedAlliance(WorldSnapshot snapshot, int from, int to) =>
        snapshot.Viewer.PeaceOffers.Any(o => o.From == from && o.To == to && o.Alliance && o.Expires > snapshot.Tick);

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

    #region Carried

    /// <summary>
    /// A row for each of the viewer's characters a faction mutual war keeps from the viewer's carries, with Get dropped.
    /// </summary>
    void AddCarried(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, string prefix)
    {
        if (!snapshot.Rules.MutualWar) return;

        foreach (var c in snapshot.Characters)
        {
            if (c.Faction != snapshot.Viewer.Faction || CarrierFaction(snapshot, c) is not { } carrier) continue;

            string text = Loc.Tr("{1} is carried by {2}", c.Name, player.ShownFactionName(carrier) ?? "");
            string action = prefix + "drop:" + c.Id.Slot.ToString(CultureInfo.InvariantCulture);
            lines.Add(new(text, Loc.Tr("Get dropped"), Action: action, ButtonWidth: 0.3f,
                Tooltip: Loc.Tr("Have the carrier put this character down. Factions not at war cannot keep each other's characters.")));
        }
    }

    /// <summary>
    /// The faction of the carrier of <paramref name="carried"/> when it is another human faction not at war with the viewer's; null otherwise. The
    /// server's test is <see cref="ClanShield"/>'s.
    /// </summary>
    static int? CarrierFaction(WorldSnapshot snapshot, CharacterSnapshot carried)
    {
        if (carried.CarriedBy.IsNone || snapshot.Characters.FirstOrDefault(c => c.Id == carried.CarriedBy) is not { } carrier) return null;

        int own = snapshot.Viewer.Faction;
        bool human = snapshot.HumanFactions.Any(f => f.Index == carrier.Faction);
        return human && carrier.Faction != own && TreatyOf(snapshot, own, carrier.Faction) != FactionTreaty.War ? carrier.Faction : null;
    }

    #endregion

    #region Presses

    /// <summary>
    /// A press of a row's button, <paramref name="verb"/> on faction <paramref name="faction"/> (for Get dropped the character's slot): sends its
    /// command (Declare war on the second press); false for a verb that is not this section's.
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
            case "alliance":
                player.Say(new OfferAllianceCommand(faction) { Tick = tick });
                return true;
            case "alliance-break":
                player.Say(new BreakAllianceCommand(faction) { Tick = tick });
                return true;
            case "drop":
                Drop(faction, tick);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Get dropped for the viewer's character in slot <paramref name="slot"/>.
    /// </summary>
    void Drop(int slot, long tick)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (snapshot.Characters.FirstOrDefault(c => c.Id.Slot == slot && c.Faction == snapshot.Viewer.Faction) is not { } carried) return;

        player.Say(new ReleaseCarriedCommand(carried.Id) { Tick = tick });
    }

    #endregion
}
