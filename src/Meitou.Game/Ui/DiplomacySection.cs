using System.Globalization;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// War and peace with another human faction (docs/simulation.md "War and peace", <b>Engine</b>), in both UI modes on the Faction tab: a player faction's
/// row there (<see cref="FactionWindow"/>, <c>OverviewFactionTab</c>) shows <see cref="Tag"/> and, opened, <see cref="Lines"/>: its treaty and the one
/// button it allows: Declare war (pressed twice, as it cannot be undone alone; "Leaders only" for a member), Offer peace, Withdraw offer, or Accept
/// peace and Decline for an offer made to the viewer's faction; with mutual war the same for war (Declare war back and Decline, Withdraw war); alliance
/// offers between neutral factions ("Leaders only" for a member); and the server's PvP zone. It reads
/// the snapshot (<see cref="WorldSnapshot.HumanFactions"/>, <see cref="WorldSnapshot.Treaties"/>, <see cref="SeatView.PeaceOffers"/>) and sends
/// <see cref="DiplomacyCommand"/>s. An offer made to the viewer's faction is also a HUD alert
/// (<see cref="Alerts"/>) with the same Accept and Decline.
/// </summary>
sealed class DiplomacySection(PlayerInterface player)
{
    #region Rows

    /// <summary>
    /// The prefix of the buttons' actions; the verb and the faction follow ("diplomacy:war:3").
    /// </summary>
    const string ActionPrefix = "diplomacy:";

    /// <summary>
    /// The text of a line under a faction's first: one character, so the line keeps its label column and its button its share of the row.
    /// </summary>
    const string BlankLabel = " ";

    /// <summary>
    /// The faction a first Declare war press named (its button then asks to confirm); -1 for none.
    /// </summary>
    int _armedWar = -1;

    /// <summary>
    /// Optional callback invoked in Meitou UI when the player clicks Declare war on a faction to open the Declare War confirmation screen
    /// showing all allies that will join on both sides.
    /// </summary>
    internal Action<int>? OnOpenDeclareWar { get; set; }

    /// <summary>
    /// Returns the coalition containing <paramref name="faction"/>, or null when none.
    /// </summary>
    internal static CoalitionView? CoalitionOf(WorldSnapshot snapshot, int faction)
    {
        for (int i = 0; i < snapshot.Coalitions.Count; i++)
        {
            if (snapshot.Coalitions[i].Members.Contains(faction)) return snapshot.Coalitions[i];
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> belong to the same active coalition.
    /// </summary>
    internal static bool IsCoalitionMate(WorldSnapshot snapshot, int a, int b) =>
        a != b && CoalitionOf(snapshot, a) is { } c && c.Members.Contains(b);

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> are the same faction, permanent treaty allies, or coalition mates.
    /// </summary>
    internal static bool IsTacticalAlly(WorldSnapshot snapshot, int a, int b) =>
        a == b || TreatyOf(snapshot, a, b) == FactionTreaty.Allied || IsCoalitionMate(snapshot, a, b);

    /// <summary>
    /// Whether <paramref name="tier"/> on something of faction <paramref name="owner"/> admits the viewer's faction in <paramref name="snapshot"/>,
    /// as the simulation has it (<see cref="FactionRelations.AllowsAccess"/>).
    /// </summary>
    internal static bool AllowsAccess(WorldSnapshot snapshot, AccessTier tier, int owner)
    {
        int viewer = snapshot.Viewer.Faction;
        return tier switch
        {
            AccessTier.Public => true,
            AccessTier.Coalition => IsTacticalAlly(snapshot, viewer, owner),
            AccessTier.Ally => viewer == owner || TreatyOf(snapshot, viewer, owner) == FactionTreaty.Allied,
            _ => viewer == owner,
        };
    }

    /// <summary>
    /// Whether the viewer's faction in <paramref name="snapshot"/> may repair a building, door or gate owned by <paramref name="owner"/>: its own,
    /// or another human faction's that is a permanent ally or coalition mate (<see cref="IsTacticalAlly"/>).
    /// </summary>
    internal static bool CanRepair(WorldSnapshot snapshot, int owner)
    {
        int viewer = snapshot.Viewer.Faction;
        if (owner == viewer) return true;
        return snapshot.HumanFactions.Any(f => f.Index == owner) && IsTacticalAlly(snapshot, viewer, owner);
    }

    /// <summary>
    /// Whether the viewer's faction in <paramref name="snapshot"/> may build inside <paramref name="outpost"/>: its own, or another human faction's
    /// outpost whose <see cref="Simulation.Production.OutpostSnapshot.AllyBuildAccess"/> permits permanent allies or coalition mates.
    /// </summary>
    internal static bool CanBuildInOutpost(WorldSnapshot snapshot, Simulation.Production.OutpostSnapshot outpost)
    {
        int viewer = snapshot.Viewer.Faction;
        if (outpost.Owner == viewer) return true;
        if (outpost.AllyBuildAccess == Simulation.Construction.OutpostBuildAccess.Off) return false;
        if (!snapshot.HumanFactions.Any(f => f.Index == outpost.Owner)) return false;

        return outpost.AllyBuildAccess switch
        {
            Simulation.Construction.OutpostBuildAccess.Ally => TreatyOf(snapshot, viewer, outpost.Owner) == FactionTreaty.Allied,
            Simulation.Construction.OutpostBuildAccess.Coalition => IsTacticalAlly(snapshot, viewer, outpost.Owner),
            _ => false,
        };
    }

    /// <summary>
    /// Whether the viewer's faction in <paramref name="snapshot"/> may build inside or on <paramref name="site"/>: its own, or a building owned by
    /// an allied outpost's owner in an outpost that permits building (<see cref="CanBuildInOutpost"/>).
    /// </summary>
    internal static bool CanBuildInSite(WorldSnapshot snapshot, Simulation.Construction.BuildingSnapshot site)
    {
        int viewer = snapshot.Viewer.Faction;
        if (site.Owner == viewer) return true;
        if (site.Town <= 0) return false;

        for (int i = 0; i < snapshot.Outposts.Count; i++)
        {
            var outpost = snapshot.Outposts[i];
            if (outpost.Number == site.Town) return outpost.Owner == site.Owner && CanBuildInOutpost(snapshot, outpost);
        }

        return false;
    }

    /// <summary>
    /// Computes the default Side A and Side B belligerent rosters when <paramref name="attacker"/> declares war on <paramref name="defender"/>,
    /// bringing in all permanent allies and coalition mates of both sides by default.
    /// </summary>
    internal static (List<int> SideA, List<int> SideB) ComputeBelligerents(WorldSnapshot snapshot, int attacker, int defender)
    {
        var active = snapshot.HumanFactions.Select(static f => f.Index);
        return WarRegistry.ComputeDefaultBelligerents(attacker, defender, active, (a, b) => IsTacticalAlly(snapshot, a, b));
    }

    /// <summary>
    /// Whether the Faction tab offers war and peace with <paramref name="faction"/>: another human faction, in the free clans mode.
    /// </summary>
    internal static bool Shown(WorldSnapshot snapshot, int faction) =>
        snapshot.Viewer.Mode == PlayerMode.FreeClans
        && faction != snapshot.Viewer.Faction
        && snapshot.HumanFactions.Any(f => f.Index == faction);

    /// <summary>
    /// The tag of a player faction's row in the faction list: its text, whether it marks an offer to the viewer's faction, and the treaty.
    /// </summary>
    internal readonly record struct RowTag(string Text, bool Offer, FactionTreaty Treaty);

    /// <summary>
    /// The tag of <paramref name="faction"/>'s row in the faction list: New offer while it has an offer open to the viewer's faction, else At war or
    /// Allied; null for a neutral faction without one, and for one <see cref="Shown"/> is false for.
    /// </summary>
    internal static RowTag? Tag(WorldSnapshot snapshot, int faction)
    {
        if (!Shown(snapshot, faction)) return null;

        int own = snapshot.Viewer.Faction;
        var treaty = TreatyOf(snapshot, own, faction);
        if (snapshot.Viewer.PeaceOffers.Any(o => o.From == faction && o.To == own && o.Expires > snapshot.Tick)
            || snapshot.Viewer.CoalitionInvites.Any(i => i.FromFaction == faction && i.Expires > snapshot.Tick)
            || snapshot.Viewer.WarProposals.Any(p => p.ProposerFaction == faction && p.TargetFaction == own && p.Expires > snapshot.Tick))
            return new(Loc.Tr("New offer"), true, treaty);

        if (treaty == FactionTreaty.War) return new(Loc.Tr("At war"), false, treaty);
        if (IsCoalitionMate(snapshot, own, faction)) return new(Loc.Tr("Coalition"), false, FactionTreaty.Allied);
        if (treaty == FactionTreaty.Allied) return new(Loc.Tr("Allied"), false, treaty);

        return null;
    }

    /// <summary>
    /// The lines of <paramref name="faction"/> (none while <see cref="Shown"/> is false): its treaty with the button its state allows and the
    /// server's PvP zone. A line with an action is a button pressed through <see cref="Press"/>.
    /// </summary>
    internal List<PlayerInterface.HudLine> Lines(WorldSnapshot snapshot, int faction)
    {
        var lines = new List<PlayerInterface.HudLine>();
        if (!Shown(snapshot, faction)) return lines;

        AddFaction(lines, snapshot, faction);
        AddCoalitionRow(lines, snapshot, faction);
        AddPvpZone(lines, snapshot);

        return lines;
    }

    /// <summary>
    /// Adds coalition status or, when the viewer leads a coalition and <paramref name="other"/> can join, an Invite to coalition button that reads
    /// Invited - withdraw invite while the coalition's invitation to it is pending.
    /// </summary>
    void AddCoalitionRow(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other)
    {
        int own = snapshot.Viewer.Faction;
        var ownCoal = CoalitionOf(snapshot, own);
        if (ownCoal is null) return;

        if (ownCoal.Members.Contains(other))
        {
            lines.Add(new(Loc.Tr("Coalition:"), ownCoal.Name, PlayerInterface.MainColour, "0.831 0.651 0.353"));
            return;
        }

        if (ownCoal.LeadFaction != own || !ClanSection.LeadsFaction(snapshot)) return;
        if (CoalitionOf(snapshot, other) is not null || TreatyOf(snapshot, own, other) == FactionTreaty.War) return;

        string id = other.ToString(CultureInfo.InvariantCulture);
        long expires = snapshot.Viewer.CoalitionInvitesSent
            .Where(i => i.ToFaction == other && i.Expires > snapshot.Tick)
            .Select(i => i.Expires)
            .FirstOrDefault();

        if (expires > snapshot.Tick)
        {
            lines.Add(new(Loc.Tr("Coalition:"), Loc.Tr("Invited - withdraw invite"), Action: ActionPrefix + "coal-withdraw:" + id,
                ButtonWidth: 0.55f, Tooltip: Loc.Tr("Your coalition has invited this faction. Click to withdraw the invitation."))
            {
                OfferRemaining = OfferCountdown.Remaining(player, expires, CoalitionRegistry.InviteLifeSeconds),
            });
            return;
        }

        lines.Add(new(Loc.Tr("Coalition:"), Loc.Tr("Invite to coalition"), Action: ActionPrefix + "coal-invite:" + id, ButtonWidth: 0.55f,
            Tooltip: Loc.Tr("Invite this faction to your temporary coalition: share combat, Coalition chat (/c), live map pips, pings, Coalition-tier access, and boss loot claims without merging.")));
    }

    /// <summary>
    /// The server's PvP zone, when it has one (<see cref="Meitou.Simulation.Session.WorldRules.PvpZone"/>).
    /// </summary>
    static void AddPvpZone(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        if (snapshot.Rules.PvpZone is not { Length: > 0 } zone) return;

        string tooltip = Loc.Tr("Characters standing in the PvP zone may attack and rob each other without a war, and doing so starts none.");
        lines.Add(new(Loc.Tr("PvP zone: {1}", zone), "", PlayerInterface.GreyColour, Tooltip: tooltip));
    }

    /// <summary>
    /// The treaty line of faction <paramref name="other"/> with the button its state allows, and Decline under an offer made to the viewer.
    /// </summary>
    void AddFaction(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other)
    {
        var treaty = TreatyOf(snapshot, snapshot.Viewer.Faction, other);
        string label = treaty == FactionTreaty.War ? Loc.Tr("At war") : TreatyName(treaty);
        string action = ActionPrefix + "{0}:" + other.ToString(CultureInfo.InvariantCulture);
        if (treaty == FactionTreaty.War) AddAtWar(lines, snapshot, other, label, action);
        else if (treaty == FactionTreaty.Allied) AddAllied(lines, snapshot, other, label, action);
        else AddNeutral(lines, snapshot, other, label, action);

        // The first treaty row holds the pending offer's action or its leadership restriction.
        int own = snapshot.Viewer.Faction;
        var pending = snapshot.Viewer.PeaceOffers.FirstOrDefault(o =>
            o.Expires > snapshot.Tick && ((o.From == other && o.To == own) || (o.From == own && o.To == other)));
        if (pending.Expires <= snapshot.Tick) return;

        lines[0] = lines[0] with { OfferRemaining = OfferCountdown.Remaining(player, pending.Expires, PeaceOffers.LifeSeconds) };
    }

    /// <summary>
    /// The buttons of an allied player faction: Break alliance (and Declare war for leaders).
    /// </summary>
    void AddAllied(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string label, string action)
    {
        if (!ClanSection.LeadsFaction(snapshot))
        {
            lines.Add(new(label, Loc.Tr("Leaders only"), ValueColour: PlayerInterface.GreyColour, Tooltip: Leadership.AllianceRefusal()));
            return;
        }

        lines.Add(new(label, Loc.Tr("Break alliance"), Action: Verb(action, "alliance-break"), ButtonWidth: 0.3f,
            Tooltip: Loc.Tr("End your permanent alliance with this faction and return to neutral.")));
        AddWarRow(lines, snapshot, other, BlankLabel, action, offeredWar: false);
    }

    /// <summary>
    /// The buttons of a neutral player faction: alliance offer/accept/withdraw/decline alongside war declaration controls, for leaders only.
    /// </summary>
    void AddNeutral(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string label, string action)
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
            AddWarRow(lines, snapshot, other, label, action, offeredWar: true);
            return;
        }

        if (!ClanSection.LeadsFaction(snapshot))
        {
            lines.Add(new(label, Loc.Tr("Leaders only"), ValueColour: PlayerInterface.GreyColour, Tooltip: Leadership.AllianceRefusal()));
            return;
        }

        AddAllianceRows(lines, snapshot, other, label, action);
        AddWarRow(lines, snapshot, other, BlankLabel, action, offeredWar: false);
    }

    /// <summary>
    /// A leader's alliance buttons for neutral faction <paramref name="other"/>: Accept alliance and Decline under its offer, Withdraw alliance
    /// for the viewer's own, else Offer alliance.
    /// </summary>
    static void AddAllianceRows(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string label, string action)
    {
        int own = snapshot.Viewer.Faction;
        if (OfferedAlliance(snapshot, other, own))
        {
            lines.Add(new(label, Loc.Tr("Accept alliance"), Action: Verb(action, "alliance"), ButtonWidth: 0.3f,
                Tooltip: Loc.Tr("Accept this permanent alliance. Keeps factions separate while sharing combat/medic aid, building repairs, Ally-tier access, allied outpost visibility, and allied map pins.")));
            lines.Add(new(BlankLabel, Loc.Tr("Decline"), Action: Verb(action, "peace-decline"), ButtonWidth: 0.3f));
        }
        else if (OfferedAlliance(snapshot, own, other))
        {
            lines.Add(new(label, Loc.Tr("Withdraw alliance"), Action: Verb(action, "peace-withdraw"), ButtonWidth: 0.3f));
        }
        else
        {
            lines.Add(new(label, Loc.Tr("Offer alliance"), Action: Verb(action, "alliance"), ButtonWidth: 0.3f,
                Tooltip: Loc.Tr("Offer a permanent alliance to this faction (both sides must accept). Keeps factions separate while sharing combat/medic aid, repairs, Ally-tier access, and war call-ins.")));
        }
    }

    /// <summary>
    /// Adds a Declare war (or Declare war back + Decline) row for <paramref name="other"/>.
    /// </summary>
    void AddWarRow(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string rowLabel, string action, bool offeredWar)
    {
        int own = snapshot.Viewer.Faction;
        if (IsCoalitionMate(snapshot, own, other))
        {
            lines.Add(new(rowLabel, Loc.Tr("In coalition"), ValueColour: PlayerInterface.GreyColour,
                Tooltip: Loc.Tr("Leave your coalition before declaring war on a coalition mate.")));
            return;
        }

        if (!ClanSection.LeadsFaction(snapshot))
        {
            lines.Add(new(rowLabel, Loc.Tr("Leaders only"), ValueColour: PlayerInterface.GreyColour, Tooltip: Leadership.WarRefusal()));
            if (offeredWar) lines.Add(new(BlankLabel, Loc.Tr("Decline"), Action: Verb(action, "peace-decline"), ButtonWidth: 0.3f));
            return;
        }

        string caption = _armedWar == other
            ? Loc.Tr("Confirm war")
            : offeredWar
                ? Loc.Tr("Declare war back")
                : Loc.Tr("Declare war");
        string tooltip = snapshot.Rules.MutualWar
            ? Loc.Tr("Declare war on this faction (brings in all allies on both sides by default). Starts when they accept.")
            : Loc.Tr("Declare war on this faction (brings in all allies on both sides by default). Peace needs both sides to agree.");
        lines.Add(new(rowLabel, caption, Action: Verb(action, "war"), ButtonWidth: 0.3f, Tooltip: tooltip));

        // In Faithful UI (when armed inline), show every ally joining on both sides before the second click confirms.
        if (_armedWar == other && OnOpenDeclareWar is null)
        {
            var (sideA, sideB) = ComputeBelligerents(snapshot, own, other);
            string namesA = string.Join(", ", sideA.Select(f => player.ShownFactionName(f) ?? ""));
            string namesB = string.Join(", ", sideB.Select(f => player.ShownFactionName(f) ?? ""));
            lines.Add(new(Loc.Tr("Attackers ({1}):", sideA.Count), namesA, PlayerInterface.MainColour, PlayerInterface.GoodColour));
            lines.Add(new(Loc.Tr("Defenders ({1}):", sideB.Count), namesB, PlayerInterface.MainColour, PlayerInterface.BadBrightColour));
        }

        if (offeredWar) lines.Add(new(BlankLabel, Loc.Tr("Decline"), Action: Verb(action, "peace-decline"), ButtonWidth: 0.3f));
    }

    /// <summary>
    /// The button of a faction the viewer's is at war with: Accept peace and Decline under its offer, Withdraw offer for the viewer's own, else
    /// Offer peace. <paramref name="action"/> is the action with <c>{0}</c> for the verb.
    /// </summary>
    static void AddAtWar(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string label, string action)
    {
        var (caption, verb, incoming) = PeaceAction(snapshot, other);
        lines.Add(new(label, Loc.Tr(caption), Action: Verb(action, verb), ButtonWidth: 0.3f));

        if (incoming) lines.Add(new(BlankLabel, Loc.Tr("Decline"), Action: Verb(action, "peace-decline"), ButtonWidth: 0.3f));
    }

    /// <summary>
    /// The faction row's primary peace action for a character of an opposing clan.
    /// </summary>
    internal (string Caption, Action Give)? PeaceVerb(CharacterSnapshot target)
    {
        var snapshot = player.Session.CurrentSnapshot;
        int other = target.Faction;
        if (!target.IsPlayer || !Shown(snapshot, other) || TreatyOf(snapshot, snapshot.Viewer.Faction, other) != FactionTreaty.War) return null;

        var (caption, verb, _) = PeaceAction(snapshot, other);
        string action = ActionPrefix + verb + ":" + other.ToString(CultureInfo.InvariantCulture);

        return ContextMenuWindow.Faction((caption, () => Press(action)));
    }

    /// <summary>
    /// The current peace action and whether the viewer can also decline an incoming offer.
    /// </summary>
    static (string Caption, string Verb, bool Incoming) PeaceAction(WorldSnapshot snapshot, int other)
    {
        int own = snapshot.Viewer.Faction;
        if (Offered(snapshot, other, own, war: false)) return (Loc.Mark("Accept peace"), "peace", true);
        if (Offered(snapshot, own, other, war: false)) return (Loc.Mark("Withdraw offer"), "peace-withdraw", false);

        return (Loc.Mark("Offer peace"), "peace", false);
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
    internal static FactionTreaty TreatyOf(WorldSnapshot snapshot, int a, int b)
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

    /// <summary>
    /// Coalition and N-to-N war lines for the Faithful UI's <c>FactionInfoPanel</c> in <see cref="PlayerMode.FreeClans"/> mode.
    /// </summary>
    internal List<PlayerInterface.HudLine> CoalitionAndWarLines(WorldSnapshot snapshot)
    {
        var lines = new List<PlayerInterface.HudLine>();
        if (snapshot.Viewer.Mode != PlayerMode.FreeClans || snapshot.HumanFactions.Count < 2) return lines;

        int own = snapshot.Viewer.Faction;
        bool leads = ClanSection.LeadsFaction(snapshot);

        // Coalition section
        lines.Add(new(Loc.Tr("---Coalition---"), "", PlayerInterface.GreyColour));
        var coal = CoalitionOf(snapshot, own);
        if (coal is null)
        {
            if (leads)
            {
                lines.Add(new(Loc.Tr("No coalition"), Loc.Tr("Form coalition"), Action: ActionPrefix + "coal-create:0", ButtonWidth: 0.42f,
                    Tooltip: Loc.Tr("Form a temporary multi-faction coalition without merging or permanent treaties: share combat, Coalition chat (/c), live map pips, pings, Coalition-tier access, and boss loot claims.")));
            }
            else
            {
                lines.Add(new(Loc.Tr("No coalition"), Loc.Tr("Leaders only"), ValueColour: PlayerInterface.GreyColour));
            }
        }
        else
        {
            AddRoster(lines, coal, own, leads);
        }

        // Incoming coalition invitations
        foreach (var inv in snapshot.Viewer.CoalitionInvites)
        {
            if (inv.Expires <= snapshot.Tick || !leads) continue;

            string id = inv.CoalitionId.ToString(CultureInfo.InvariantCulture);
            lines.Add(new(Loc.Tr("Invite: {1}", inv.CoalitionName), Loc.Tr("Accept"), Action: ActionPrefix + "coal-accept:" + id,
                ButtonWidth: 0.3f));
            lines.Add(new(BlankLabel, Loc.Tr("Decline"), Action: ActionPrefix + "coal-decline:" + id, ButtonWidth: 0.3f));
        }

        foreach (var other in snapshot.Coalitions)
        {
            if (other != coal) AddRoster(lines, other, own, leads: false);
        }

        AddWars(lines, snapshot, own, leads);

        return lines;
    }

    /// <summary>
    /// Lists member factions and their lead. Only the viewer's own coalition gets management buttons.
    /// </summary>
    void AddRoster(List<PlayerInterface.HudLine> lines, CoalitionView coal, int own, bool leads)
    {
        bool isLead = coal.LeadFaction == own;
        lines.Add(new(coal.Name, Loc.Tr("{1} factions", coal.Members.Count), "0.831 0.651 0.353", PlayerInterface.MainColour));
        foreach (int m in coal.Members)
        {
            string mName = (player.ShownFactionName(m) ?? "") + (m == coal.LeadFaction ? " (" + Loc.Tr("Lead") + ")" : "");
            if (isLead && leads && m != own)
            {
                lines.Add(new(mName, Loc.Tr("Kick"), Action: ActionPrefix + "coal-kick:" + m.ToString(CultureInfo.InvariantCulture),
                    ButtonWidth: 0.28f));
            }
            else
            {
                lines.Add(new("  " + mName, ""));
            }
        }

        if (leads)
        {
            lines.Add(new(BlankLabel, Loc.Tr("Leave coalition"), Action: ActionPrefix + "coal-leave:0", ButtonWidth: 0.42f));
            if (isLead) lines.Add(new(BlankLabel, Loc.Tr("Disband"), Action: ActionPrefix + "coal-disband:0", ButtonWidth: 0.42f));
        }
    }

    /// <summary>
    /// Appends active wars and pending proposals to the faction panel.
    /// </summary>
    void AddWars(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int own, bool leads)
    {
        bool hasWars = snapshot.ActiveWars.Count > 0 || snapshot.Viewer.WarProposals.Any(p => p.Expires > snapshot.Tick);
        if (!hasWars) return;

        lines.Add(new(Loc.Tr("---Active Wars---"), "", PlayerInterface.GreyColour));
        foreach (var prop in snapshot.Viewer.WarProposals)
        {
            if (prop.Expires <= snapshot.Tick) continue;

            string pid = prop.Id.ToString(CultureInfo.InvariantCulture);
            string aNames = string.Join(", ", prop.SideA.Select(f => player.ShownFactionName(f) ?? ""));
            string bNames = string.Join(", ", prop.SideB.Select(f => player.ShownFactionName(f) ?? ""));
            lines.Add(new(Loc.Tr("Proposed War:"), aNames + " vs " + bNames, PlayerInterface.BadBrightColour, PlayerInterface.MainColour));
            if (leads && prop.TargetFaction == own)
            {
                lines.Add(new(BlankLabel, Loc.Tr("Accept war"), Action: ActionPrefix + "warprop-accept:" + pid, ButtonWidth: 0.35f));
                lines.Add(new(BlankLabel, Loc.Tr("Decline"), Action: ActionPrefix + "warprop-decline:" + pid, ButtonWidth: 0.35f));
            }
            else if (leads && prop.ProposerFaction == own)
            {
                lines.Add(new(BlankLabel, Loc.Tr("Withdraw"), Action: ActionPrefix + "warprop-withdraw:" + pid, ButtonWidth: 0.35f));
            }
        }

        foreach (var war in snapshot.ActiveWars)
        {
            string wid = war.Id.ToString(CultureInfo.InvariantCulture);
            string aNames = string.Join(", ", war.SideA.Select(f => player.ShownFactionName(f) ?? ""));
            string bNames = string.Join(", ", war.SideB.Select(f => player.ShownFactionName(f) ?? ""));
            lines.Add(new(war.Name, Loc.Tr("{1} vs {2}", war.SideA.Count, war.SideB.Count), PlayerInterface.BadBrightColour, PlayerInterface.MainColour));
            lines.Add(new(Loc.Tr("Side A:"), aNames));
            lines.Add(new(Loc.Tr("Side B:"), bNames));

            bool inWar = war.SideA.Contains(own) || war.SideB.Contains(own);
            if (inWar)
            {
                bool isLeader = war.LeaderA == own || war.LeaderB == own;
                if (isLeader)
                    lines.Add(new(BlankLabel, Loc.Tr("Offer bloc peace"), Action: ActionPrefix + "warpeace-bloc:" + wid, ButtonWidth: 0.45f));
                else
                    lines.Add(new(BlankLabel, Loc.Tr("Separate peace"), Action: ActionPrefix + "warpeace-sep:" + wid, ButtonWidth: 0.45f));

                foreach (var po in snapshot.Viewer.WarPeaceOffers)
                {
                    if (po.WarId != war.Id || po.Expires <= snapshot.Tick) continue;

                    bool fromA = war.SideA.Contains(po.FromFaction);
                    int expectedLeader = fromA ? war.LeaderB : war.LeaderA;
                    if (own != expectedLeader) continue;

                    string pair = wid + ":" + po.FromFaction.ToString(CultureInfo.InvariantCulture);
                    lines.Add(new(Loc.Tr("Peace from {1}", player.ShownFactionName(po.FromFaction) ?? ""), Loc.Tr("Accept peace"),
                        Action: ActionPrefix + "warpeace-accept:" + pair, ButtonWidth: 0.38f));
                    lines.Add(new(BlankLabel, Loc.Tr("Decline"), Action: ActionPrefix + "warpeace-decline:" + pair, ButtonWidth: 0.38f));
                }
            }
            else if (leads)
            {
                lines.Add(new(BlankLabel, Loc.Tr("Join Side A"), Action: ActionPrefix + "warjoin-a:" + wid, ButtonWidth: 0.38f));
                lines.Add(new(BlankLabel, Loc.Tr("Join Side B"), Action: ActionPrefix + "warjoin-b:" + wid, ButtonWidth: 0.38f));
            }
        }
    }

    /// <summary>
    /// HUD banner alert for coalition invitations, N-to-N war proposals, war peace offers, and mid-war reinforcement requests.
    /// </summary>
    internal readonly record struct BlocAlert(string Key, long Expires, float LifeSeconds, string Title, string Detail, string? Accept,
        string AcceptAction, string? DeclineAction);

    /// <summary>
    /// Incoming coalition and N-to-N war HUD alerts for <see cref="Hud.HudBanners"/>.
    /// </summary>
    internal IEnumerable<BlocAlert> BlocAlerts(WorldSnapshot snapshot)
    {
        if (snapshot.Viewer.Mode != PlayerMode.FreeClans) yield break;

        int own = snapshot.Viewer.Faction;
        bool leads = ClanSection.LeadsFaction(snapshot);

        foreach (var inv in snapshot.Viewer.CoalitionInvites)
        {
            if (inv.Expires <= snapshot.Tick) continue;

            string id = inv.CoalitionId.ToString(CultureInfo.InvariantCulture);
            string from = player.ShownFactionName(inv.FromFaction) ?? "";
            yield return new("ci:" + id + ":" + inv.Expires, inv.Expires, CoalitionRegistry.InviteLifeSeconds,
                Loc.Tr("Coalition invite: {1}", inv.CoalitionName),
                Loc.Tr("{1} invited your faction to join their coalition.", from),
                leads ? Loc.Tr("Accept") : null,
                ActionPrefix + "coal-accept:" + id,
                leads ? ActionPrefix + "coal-decline:" + id : null);
        }

        foreach (var prop in snapshot.Viewer.WarProposals)
        {
            if (prop.Expires <= snapshot.Tick || prop.TargetFaction != own) continue;

            string pid = prop.Id.ToString(CultureInfo.InvariantCulture);
            string from = player.ShownFactionName(prop.ProposerFaction) ?? "";
            yield return new("wp:" + pid + ":" + prop.Expires, prop.Expires, WarRegistry.OfferLifeSeconds,
                Loc.Tr("War challenge: {1} ({2} vs {3})", from, prop.SideA.Count, prop.SideB.Count),
                Loc.Tr("Allies on both sides join automatically when accepted."),
                leads ? Loc.Tr("Accept war") : null,
                ActionPrefix + "warprop-accept:" + pid,
                leads ? ActionPrefix + "warprop-decline:" + pid : null);
        }

        foreach (var po in snapshot.Viewer.WarPeaceOffers)
        {
            if (po.Expires <= snapshot.Tick) continue;
            var war = snapshot.ActiveWars.FirstOrDefault(w => w.Id == po.WarId);
            if (war is null) continue;

            bool fromA = war.SideA.Contains(po.FromFaction);
            if (own != (fromA ? war.LeaderB : war.LeaderA)) continue;

            string pair = war.Id.ToString(CultureInfo.InvariantCulture) + ":" + po.FromFaction.ToString(CultureInfo.InvariantCulture);
            string from = player.ShownFactionName(po.FromFaction) ?? "";
            yield return new("wpo:" + pair + ":" + po.Expires, po.Expires, WarRegistry.OfferLifeSeconds,
                po.Separate ? Loc.Tr("Separate peace: {1}", from) : Loc.Tr("Bloc peace: {1}", from),
                Loc.Tr("Offer to end fighting in {1}.", war.Name),
                Loc.Tr("Accept peace"),
                ActionPrefix + "warpeace-accept:" + pair,
                ActionPrefix + "warpeace-decline:" + pair);
        }

        foreach (var req in snapshot.Viewer.WarJoinRequests)
        {
            if (req.Expires <= snapshot.Tick) continue;
            var war = snapshot.ActiveWars.FirstOrDefault(w => w.Id == req.WarId);
            if (war is null) continue;

            bool needA = own == war.LeaderA && !req.ApprovedA;
            bool needB = own == war.LeaderB && !req.ApprovedB;
            if (!needA && !needB) continue;

            string pair = war.Id.ToString(CultureInfo.InvariantCulture) + ":" + req.Faction.ToString(CultureInfo.InvariantCulture);
            string fac = player.ShownFactionName(req.Faction) ?? "";
            yield return new("wjr:" + pair + ":" + req.Expires, req.Expires, WarRegistry.OfferLifeSeconds,
                Loc.Tr("War reinforcement: {1}", fac),
                Loc.Tr("Requests to join {1} in {2}.", req.JoinSideB ? Loc.Tr("Side B") : Loc.Tr("Side A"), war.Name),
                leads ? Loc.Tr("Approve") : null,
                ActionPrefix + "warjoin-accept:" + pair,
                leads ? ActionPrefix + "warjoin-decline:" + pair : null);
        }
    }

    #endregion

    #region Offer alerts

    /// <summary>
    /// The HUD alert of an open offer to the viewer's faction: the offer, its title and the line under it, the Accept button's caption (null: the
    /// viewer may not accept it) and the actions <see cref="Press"/> takes for Accept and Decline (null: the viewer may not decline it).
    /// </summary>
    internal readonly record struct OfferAlert(PeaceOffer Offer, string Title, string Detail, string? Accept, string AcceptAction,
        string? DeclineAction);

    /// <summary>
    /// The alerts of the open peace, alliance and war offers other human factions made the viewer's, oldest first; none while <see cref="Shown"/> is
    /// false for the offering faction. Accept does what the faction row's button does: the same command, and Declare war back pressed twice.
    /// </summary>
    internal IEnumerable<OfferAlert> Alerts(WorldSnapshot snapshot)
    {
        int own = snapshot.Viewer.Faction;
        foreach (var offer in snapshot.Viewer.PeaceOffers)
        {
            if (offer.To != own || offer.Expires <= snapshot.Tick || !Shown(snapshot, offer.From)) continue;

            yield return Alert(snapshot, offer);
        }
    }

    /// <summary>
    /// The alert of <paramref name="offer"/>, made to the viewer's faction.
    /// </summary>
    OfferAlert Alert(WorldSnapshot snapshot, PeaceOffer offer)
    {
        string name = player.ShownFactionName(offer.From) ?? "";
        string action = ActionPrefix + "{0}:" + offer.From.ToString(CultureInfo.InvariantCulture);
        string decline = Verb(action, "peace-decline");
        if (offer.Alliance)
        {
            string allianceTitle = Loc.Tr("Alliance offer: {1}", name);
            if (!ClanSection.LeadsFaction(snapshot)) return new(offer, allianceTitle, Leadership.AllianceRefusal(), null, "", null);

            return new(offer, allianceTitle, Loc.Tr("They offer an alliance."), Loc.Tr("Accept alliance"), Verb(action, "alliance"), decline);
        }

        if (!offer.War)
        {
            string peaceTitle = Loc.Tr("Peace offer: {1}", name);
            return new(offer, peaceTitle, Loc.Tr("They offer to end the war."), Loc.Tr("Accept peace"), Verb(action, "peace"), decline);
        }

        string title = Loc.Tr("War offer: {1}", name);
        if (!ClanSection.LeadsFaction(snapshot)) return new(offer, title, Leadership.WarRefusal(), null, "", decline);

        string accept = _armedWar == offer.From ? Loc.Tr("Confirm war") : Loc.Tr("Declare war back");
        return new(offer, title, Loc.Tr("The war starts when you declare it too."), accept, Verb(action, "war"), decline);
    }

    #endregion

    #region Carried

    /// <summary>
    /// Whether <paramref name="carried"/> (belonging to the viewer's faction) is carried by another human faction that the viewer may ask to drop it
    /// (<see cref="ReleaseCarriedCommand"/>): carried after an accepted pick-up offer (<see cref="CharacterSnapshot.CarriedByConsent"/>), by a
    /// permanent ally or coalition mate (<see cref="IsTacticalAlly"/>), or under mutual war by a faction not at war with the viewer's.
    /// </summary>
    internal static bool CanGetDropped(WorldSnapshot snapshot, CharacterSnapshot carried, out CharacterSnapshot carrier, out int carrierFaction)
    {
        carrier = default!;
        carrierFaction = -1;
        if (carried.Faction != snapshot.Viewer.Faction || carried.CarriedBy.IsNone) return false;
        if (snapshot.Characters.FirstOrDefault(c => c.Id == carried.CarriedBy) is not { } found) return false;

        int own = snapshot.Viewer.Faction;
        if (found.Faction == own || !snapshot.HumanFactions.Any(f => f.Index == found.Faction)) return false;

        bool allowed = carried.CarriedByConsent
            || IsTacticalAlly(snapshot, own, found.Faction)
            || snapshot.Rules.MutualWar && TreatyOf(snapshot, own, found.Faction) != FactionTreaty.War;
        if (!allowed) return false;

        carrier = found;
        carrierFaction = found.Faction;
        return true;
    }

    #endregion

    #region Presses

    /// <summary>
    /// A press of the line whose action is <paramref name="action"/>: sends the command it stands for (Declare war on the second press); false for an
    /// action that is not this section's.
    /// </summary>
    internal bool Press(string action)
    {
        if (!action.StartsWith(ActionPrefix, StringComparison.Ordinal)) return false;

        string[] parts = action[ActionPrefix.Length..].Split(':');
        int number = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1;
        int second = parts.Length > 2 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) ? m : -1;
        return Press(parts[0], number, second, player.Session.CommandTick);
    }

    /// <summary>
    /// A press of a line's button, <paramref name="verb"/> on <paramref name="faction"/> (and optional <paramref name="second"/>): sends its
    /// command; false for a verb that is not this section's.
    /// </summary>
    bool Press(string verb, int faction, int second, long tick)
    {
        if (faction < 0) return false;

        if (verb != "war") _armedWar = -1;
        switch (verb)
        {
            case "war" when OnOpenDeclareWar is { } openDialog:
                openDialog(faction);
                return true;
            case "war" when _armedWar != faction:
                _armedWar = faction;
                return true;
            case "war":
                _armedWar = -1;
                player.Say(new WarDeclareBlocCommand(faction, IncludeAllies: true) { Tick = tick });
                return true;
            case "coal-create":
                player.Say(new CoalitionCreateCommand("") { Tick = tick });
                return true;
            case "coal-invite":
                player.Say(new CoalitionInviteCommand(faction) { Tick = tick });
                return true;
            case "coal-withdraw":
                player.Say(new CoalitionWithdrawInviteCommand(faction) { Tick = tick });
                return true;
            case "coal-accept":
                player.Say(new CoalitionRespondCommand(faction, Accept: true) { Tick = tick });
                return true;
            case "coal-decline":
                player.Say(new CoalitionRespondCommand(faction, Accept: false) { Tick = tick });
                return true;
            case "coal-leave":
                player.Say(new CoalitionLeaveCommand() { Tick = tick });
                return true;
            case "coal-kick":
                player.Say(new CoalitionKickCommand(faction) { Tick = tick });
                return true;
            case "coal-lead":
                player.Say(new CoalitionTransferLeadCommand(faction) { Tick = tick });
                return true;
            case "coal-disband":
                player.Say(new CoalitionDisbandCommand() { Tick = tick });
                return true;
            case "warprop-accept":
                player.Say(new WarRespondProposalCommand(faction, Accept: true) { Tick = tick });
                return true;
            case "warprop-decline":
                player.Say(new WarRespondProposalCommand(faction, Accept: false) { Tick = tick });
                return true;
            case "warprop-withdraw":
                player.Say(new WarWithdrawProposalCommand(faction) { Tick = tick });
                return true;
            case "warpeace-bloc":
                player.Say(new WarOfferPeaceCommand(faction, Separate: false) { Tick = tick });
                return true;
            case "warpeace-sep":
                player.Say(new WarOfferPeaceCommand(faction, Separate: true) { Tick = tick });
                return true;
            case "warpeace-accept":
                player.Say(new WarRespondPeaceCommand(faction, second, Accept: true) { Tick = tick });
                return true;
            case "warpeace-decline":
                player.Say(new WarRespondPeaceCommand(faction, second, Accept: false) { Tick = tick });
                return true;
            case "warjoin-a":
                player.Say(new WarRequestJoinCommand(faction, JoinSideB: false) { Tick = tick });
                return true;
            case "warjoin-b":
                player.Say(new WarRequestJoinCommand(faction, JoinSideB: true) { Tick = tick });
                return true;
            case "warjoin-accept":
                player.Say(new WarRespondJoinCommand(faction, second, Approve: true) { Tick = tick });
                return true;
            case "warjoin-decline":
                player.Say(new WarRespondJoinCommand(faction, second, Approve: false) { Tick = tick });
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
            default:
                return false;
        }
    }

    #endregion
}
