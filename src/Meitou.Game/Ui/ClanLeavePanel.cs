using System.Globalization;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// Two-column Leave faction picker inside the Clan tab (both UI styles: <see cref="ClanTab"/> and <see cref="Hud.OverviewClanTab"/>): optional new
/// clan name and summary on the left, controllable squads and characters on the right. Defaults to living members of squads delegated to the viewer
/// (falling back to the viewer's selection) and sends <see cref="ClanLeaveCommand"/> on confirmation.
/// </summary>
sealed class ClanLeavePanel(PlayerInterface player)
{
    #region Constants and state

    /// <summary>
    /// Whether the Leave faction picker is currently open.
    /// </summary>
    bool _active;

    /// <summary>
    /// The faction the viewer belonged to when the picker opened; leaving or moving closes it.
    /// </summary>
    int _faction = -1;

    /// <summary>
    /// The invitation being accepted when open in accept mode; null when open in leave mode.
    /// </summary>
    ClanInvite? _accepting;

    /// <summary>
    /// The characters currently ticked to leave with the viewer.
    /// </summary>
    readonly HashSet<CharacterId> _picked = [];

    /// <summary>
    /// What the character/squad search box holds.
    /// </summary>
    internal string Search { get; set; } = "";

    #endregion

    #region Lifecycle

    /// <summary>
    /// Whether the viewer can leave its current faction: FreeClans mode, not seat 0, and sharing the faction with at least one other player.
    /// </summary>
    internal static bool CanLeave(WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        return viewer.Mode == PlayerMode.FreeClans
            && viewer.SeatId != 0
            && !ClanSection.IsSolo(snapshot);
    }

    /// <summary>
    /// Whether the picker is open for <paramref name="snapshot"/>; closes itself if the viewer can no longer leave/accept or changed faction.
    /// </summary>
    internal bool IsActive(WorldSnapshot snapshot)
    {
        if (!_active) return false;
        if (snapshot.Viewer.Faction != _faction || snapshot.Viewer.Mode != PlayerMode.FreeClans || snapshot.Viewer.SeatId == 0)
        {
            Close();
            return false;
        }

        if (_accepting is { } invite)
        {
            if (snapshot.Viewer.Invites.Any(i => i.From == invite.From && i.Faction == invite.Faction && i.Expires > snapshot.Tick)) return true;

            Close();
            return false;
        }

        if (CanLeave(snapshot)) return true;

        Close();
        return false;
    }

    /// <summary>
    /// Opens the picker in leave mode for <paramref name="snapshot"/>, pre-picking delegated squads (or the viewer's selection).
    /// </summary>
    internal void Open(WorldSnapshot snapshot)
    {
        if (!CanLeave(snapshot)) return;

        _active = true;
        _accepting = null;
        _faction = snapshot.Viewer.Faction;
        Search = "";
        PickDefaults(snapshot);
    }

    /// <summary>
    /// Opens the picker in accept mode for <paramref name="invite"/>, pre-picking delegated squads (or the viewer's selection) up to the target
    /// faction's available room.
    /// </summary>
    internal void OpenAccept(WorldSnapshot snapshot, ClanInvite invite)
    {
        if (snapshot.Viewer.Mode != PlayerMode.FreeClans || snapshot.Viewer.SeatId == 0) return;

        _active = true;
        _accepting = invite;
        _faction = snapshot.Viewer.Faction;
        Search = "";
        PickDefaults(snapshot);
    }

    /// <summary>
    /// Closes the picker and clears its staged state.
    /// </summary>
    internal void Close()
    {
        _active = false;
        _accepting = null;
        _faction = -1;
        _picked.Clear();
        Search = "";
    }

    #endregion

    #region Layout

    /// <summary>
    /// Left-column lines: new clan name box (leave mode) or target room preview (accept mode), Confirm / Cancel buttons, and character count summary.
    /// </summary>
    internal List<PlayerInterface.HudLine> LeftLines(WorldSnapshot snapshot, string prefix, out int nameLine)
    {
        var context = BuildContext(snapshot);
        PrunePicked(context);

        if (_accepting is { } invite) return AcceptLeftLines(snapshot, invite, context, prefix, out nameLine);

        var lines = new List<PlayerInterface.HudLine>
        {
            new(Loc.Tr("---Leave faction---"), "", PlayerInterface.GreyColour),
            new(Loc.Tr("Your faction"), player.ShownFactionName(snapshot.Viewer.Faction) ?? ""),
            new(Loc.Tr("New faction name"), "", PlayerInterface.GreyColour),
        };

        nameLine = lines.Count;
        lines.Add(new(ClanSection.BoxLabel, Loc.Tr("Confirm leave"), Action: prefix + "leave:confirm", ButtonWidth: ClanSection.ButtonShare,
            Tooltip: Loc.Tr("Leave this faction with the picked characters and found your new faction.")));
        lines.Add(new(ClanSection.BoxLabel, Loc.Tr("Cancel"), Action: prefix + "leave:cancel", ButtonWidth: ClanSection.ButtonShare));

        AddCountLines(lines, context, prefix, accepting: false);
        return lines;
    }

    /// <summary>
    /// Left-column lines in accept mode: target faction name, live head/squad room preview, Confirm join / Cancel, and taking count.
    /// </summary>
    List<PlayerInterface.HudLine> AcceptLeftLines(WorldSnapshot snapshot, ClanInvite invite, LeaveContext context, string prefix, out int nameLine)
    {
        nameLine = -1;
        var target = snapshot.HumanFactions.FirstOrDefault(hf => hf.Index == invite.Faction);
        int cap = player.SquadWindows.FactionHeadCap(snapshot, invite.Faction, extraMembers: 1);
        int maxSquads = player.SquadWindows.MaxSquadsCap(snapshot);
        string room = target.CappedHeads.ToString(CultureInfo.InvariantCulture) + " / " + cap.ToString(CultureInfo.InvariantCulture);
        string squads = target.SquadCount.ToString(CultureInfo.InvariantCulture) + " / " + maxSquads.ToString(CultureInfo.InvariantCulture);

        var lines = new List<PlayerInterface.HudLine>
        {
            new(Loc.Tr("---Accept invitation---"), "", PlayerInterface.GreyColour),
            new(Loc.Tr("Joining"), player.ShownFactionName(invite.Faction) ?? ""),
            new(Loc.Tr("Target capacity"), room),
            new(Loc.Tr("Target squads"), squads),
            new(ClanSection.BoxLabel, Loc.Tr("Confirm join"), Action: prefix + "leave:confirm", ButtonWidth: ClanSection.ButtonShare,
                Tooltip: Loc.Tr("Join this faction with the picked characters.")),
            new(ClanSection.BoxLabel, Loc.Tr("Cancel"), Action: prefix + "leave:cancel", ButtonWidth: ClanSection.ButtonShare),
        };

        AddCountLines(lines, context, prefix, accepting: true);
        return lines;
    }

    /// <summary>
    /// Appends the taking counter, hint text and Default / Clear buttons to the left column.
    /// </summary>
    void AddCountLines(List<PlayerInterface.HudLine> lines, LeaveContext context, string prefix, bool accepting)
    {
        int taking = _picked.Count + context.Departed;
        int maximum = context.MaxTake + context.Departed;
        string count = maximum > 0
            ? taking.ToString(CultureInfo.InvariantCulture) + " / " + maximum.ToString(CultureInfo.InvariantCulture)
            : "0";
        lines.Add(new(Loc.Tr("Taking"), count));

        if (accepting && context.MaxTake == 0)
            lines.Add(new(Loc.Tr("Target faction has no room; you will join without characters."), "", PlayerInterface.GreyColour));
        else if (!accepting && maximum == 0)
            lines.Add(new(Loc.Tr("Your faction must keep at least one character."), "", PlayerInterface.GreyColour));
        else if (!accepting && taking == 0)
            lines.Add(new(Loc.Tr("Pick at least one character to take with you."), "", PlayerInterface.GreyColour));

        if (context.Eligible.Count > 0 && context.MaxTake > 0)
        {
            lines.Add(new(ClanSection.BoxLabel, Loc.Tr("Default"), Action: prefix + "leave:default", ButtonWidth: ClanSection.ButtonShare,
                Tooltip: Loc.Tr("Pick your delegated squads, or your selected characters.")));
            lines.Add(new(ClanSection.BoxLabel, Loc.Tr("Clear"), Action: prefix + "leave:clear", ButtonWidth: ClanSection.ButtonShare,
                Tooltip: Loc.Tr("Unpick every character.")));
        }
    }

    /// <summary>
    /// Right-column lines: search box, then controllable squads (delegated first) with squad and character toggles.
    /// </summary>
    internal List<PlayerInterface.HudLine> RightLines(WorldSnapshot snapshot, string prefix, out int searchLine)
    {
        var context = BuildContext(snapshot);
        PrunePicked(context);

        var lines = new List<PlayerInterface.HudLine> { new(Loc.Tr("---Characters to take---"), "", PlayerInterface.GreyColour) };
        searchLine = lines.Count;
        lines.Add(new(ClanSection.BoxLabel, ""));

        int added = 0;
        foreach (var squad in context.Squads) added += AddSquadRows(lines, squad, context.Held, prefix);

        if (added == 0)
        {
            string empty = Search.Trim().Length > 0 ? Loc.Tr("No character matches the search.") : Loc.Tr("No characters available to take.");
            lines.Add(new(empty, "", PlayerInterface.GreyColour));
        }

        return lines;
    }

    /// <summary>
    /// Appends one squad header and its matching living members to <paramref name="lines"/>; returns how many rows were added.
    /// </summary>
    int AddSquadRows(List<PlayerInterface.HudLine> lines, SquadGroup squad, HashSet<CharacterId> held, string prefix)
    {
        bool squadMatches = ClanSection.Matches(Search, squad.View.Name);
        var shown = squadMatches ? squad.Members : [.. squad.Members.Where(c => ClanSection.Matches(Search, c.Name))];
        if (shown.Count == 0) return 0;

        int eligible = 0;
        int picked = 0;
        foreach (var member in squad.Members)
        {
            if (held.Contains(member.Id)) continue;

            eligible++;
            if (_picked.Contains(member.Id)) picked++;
        }

        string title = squad.Delegated ? Loc.Tr("{1} (delegated)", squad.View.Name) : squad.View.Name;
        string label = title + " (" + picked.ToString(CultureInfo.InvariantCulture) + "/" + eligible.ToString(CultureInfo.InvariantCulture) + ")";
        if (eligible > 0)
        {
            bool allPicked = picked == eligible;
            string caption = allPicked ? Loc.Tr("Clear") : Loc.Tr("Take squad");
            string id = squad.View.Id.ToString(CultureInfo.InvariantCulture);
            lines.Add(new(label, caption, Action: prefix + "leave:squad:" + id, ButtonWidth: 0.35f) { Switched = allPicked });
        }
        else
        {
            lines.Add(new(label, Loc.Tr("In use"), PlayerInterface.GreyColour, Tooltip: Loc.Tr("Selected by another player of your faction.")));
        }

        foreach (var member in shown) AddCharacterRow(lines, member, held.Contains(member.Id), prefix);
        return 1 + shown.Count;
    }

    /// <summary>
    /// Appends one character row: non-pickable when another online player holds it, otherwise a Take / Taking toggle.
    /// </summary>
    void AddCharacterRow(List<PlayerInterface.HudLine> lines, CharacterSnapshot member, bool inUse, string prefix)
    {
        string name = "  " + member.Name;
        if (inUse)
        {
            lines.Add(new(name, Loc.Tr("In use"), PlayerInterface.GreyColour, Tooltip: Loc.Tr("Selected by another player of your faction.")));
            return;
        }

        bool taking = _picked.Contains(member.Id);
        string id = member.Id.Slot.ToString(CultureInfo.InvariantCulture) + ":" + member.Id.Generation.ToString(CultureInfo.InvariantCulture);
        lines.Add(new(name, taking ? Loc.Tr("Taking") : Loc.Tr("Take"), Action: prefix + "leave:char:" + id, ButtonWidth: 0.3f) { Switched = taking });
    }

    #endregion

    #region Actions

    /// <summary>
    /// Handles a <c>clan:leave:...</c> button press. Returns true when the caller should clear the clan name box.
    /// </summary>
    internal bool Press(string[] parts, string clanName, long tick)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!IsActive(snapshot) || parts.Length < 2) return false;

        switch (parts[1])
        {
            case "cancel":
                Close();
                return true;
            case "default":
                PickDefaults(snapshot);
                return false;
            case "clear":
                _picked.Clear();
                return false;
            case "squad" when parts.Length > 2 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int squadId):
                ToggleSquad(snapshot, squadId);
                return false;
            case "char" when parts.Length > 3
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot)
                && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int generation):
                ToggleCharacter(snapshot, new CharacterId(slot, generation));
                return false;
            case "confirm":
                return Confirm(snapshot, clanName, tick);
        }

        return false;
    }

    /// <summary>
    /// Toggles one character in <see cref="_picked"/>, notifying if the cap is reached.
    /// </summary>
    void ToggleCharacter(WorldSnapshot snapshot, CharacterId id)
    {
        var context = BuildContext(snapshot);
        PrunePicked(context);
        if (_picked.Remove(id)) return;
        if (!context.EligibleSet.Contains(id)) return;

        if (_picked.Count >= context.MaxTake)
        {
            NotifyLimit(context.MaxTake);
            return;
        }

        _picked.Add(id);
    }

    /// <summary>
    /// Toggles every eligible character of squad <paramref name="squadId"/>, up to the cap.
    /// </summary>
    void ToggleSquad(WorldSnapshot snapshot, int squadId)
    {
        var context = BuildContext(snapshot);
        PrunePicked(context);
        if (context.Squads.FirstOrDefault(s => s.View.Id == squadId) is not { } squad) return;

        var eligible = squad.Members.Where(c => context.EligibleSet.Contains(c.Id)).Select(c => c.Id).ToList();
        if (eligible.Count == 0) return;

        if (eligible.All(_picked.Contains))
        {
            foreach (var id in eligible) _picked.Remove(id);
            return;
        }

        bool capped = false;
        foreach (var id in eligible)
        {
            if (_picked.Contains(id)) continue;
            if (_picked.Count >= context.MaxTake)
            {
                capped = true;
                break;
            }

            _picked.Add(id);
        }

        if (capped) NotifyLimit(context.MaxTake);
    }

    /// <summary>
    /// Sends <see cref="ClanLeaveCommand"/> or <see cref="ClanAcceptCommand"/> for the picked characters and closes the picker.
    /// </summary>
    bool Confirm(WorldSnapshot snapshot, string clanName, long tick)
    {
        var context = BuildContext(snapshot);
        PrunePicked(context);

        var ids = context.Eligible.Where(_picked.Contains).Take(context.MaxTake).ToList();
        if (_accepting is { } invite)
        {
            player.Say(new ClanAcceptCommand(invite.From, ids) { Tick = tick });
            Close();
            return false;
        }

        if (ids.Count == 0 && context.Departed == 0)
        {
            string message = context.MaxTake == 0
                ? Loc.Tr("Your faction must keep at least one character.")
                : Loc.Tr("Pick at least one character to take with you.");
            player.Notice(message, false);
            return false;
        }

        // An empty list requests the server's default, which can return a group larger than the wire's explicit list.
        if (context.Joined.Count > ClanSection.MaxWireMovers && context.Joined.Take(context.MaxTake).All(_picked.Contains))
            ids.Clear();

        player.Say(new ClanLeaveCommand(ids) { Name = clanName.Trim(), Tick = tick });
        Close();
        return true;
    }

    /// <summary>
    /// Shows the cap notice for <paramref name="maxTake"/>.
    /// </summary>
    void NotifyLimit(int maxTake)
    {
        string message = maxTake == 0
            ? Loc.Tr("Your faction must keep at least one character.")
            : Loc.Tr("You can take at most {1} characters.", maxTake);
        player.Notice(message, false);
    }

    #endregion

    #region Eligibility and defaults

    /// <summary>
    /// One controllable squad with its living members and whether it is explicitly delegated to the viewer.
    /// </summary>
    sealed record SquadGroup(SquadView View, List<CharacterSnapshot> Members, bool Delegated, bool Exclusive);

    /// <summary>
    /// Snapshot-derived eligibility for leaving: ordered squads, characters held by other online players, eligible ids and the count cap.
    /// </summary>
    readonly record struct LeaveContext(List<SquadGroup> Squads, HashSet<CharacterId> Held, List<CharacterId> Eligible, HashSet<CharacterId> EligibleSet,
        int MaxTake, List<CharacterId> Joined, int Departed);

    /// <summary>
    /// Prefer characters brought on joining, then explicitly delegated squads, then the current selection.
    /// </summary>
    void PickDefaults(WorldSnapshot snapshot)
    {
        _picked.Clear();
        var context = BuildContext(snapshot);
        if (context.MaxTake <= 0) return;

        if (context.Joined.Count > 0 || context.Departed > 0)
        {
            foreach (var id in context.Joined.Take(context.MaxTake)) _picked.Add(id);

            return;
        }

        var delegated = context.Squads
            .Where(s => s.Delegated)
            .SelectMany(s => s.Members)
            .Where(c => context.EligibleSet.Contains(c.Id))
            .Select(c => c.Id)
            .Distinct()
            .ToList();

        IEnumerable<CharacterId> source = delegated.Count > 0
            ? delegated
            : context.Squads
                .SelectMany(s => s.Members)
                .Where(c => c.Selected && context.EligibleSet.Contains(c.Id))
                .Select(c => c.Id)
                .Distinct();

        foreach (var id in source.Take(context.MaxTake)) _picked.Add(id);
    }

    /// <summary>
    /// Drops characters no longer eligible and trims <see cref="_picked"/> to <see cref="LeaveContext.MaxTake"/>.
    /// </summary>
    void PrunePicked(LeaveContext context)
    {
        _picked.RemoveWhere(id => !context.EligibleSet.Contains(id));
        if (_picked.Count <= context.MaxTake) return;

        var keep = context.Eligible.Where(_picked.Contains).Take(context.MaxTake).ToHashSet();
        _picked.IntersectWith(keep);
    }

    /// <summary>
    /// Builds the controllable squad groups, held characters, eligible ids and cap from <paramref name="snapshot"/>.
    /// </summary>
    LeaveContext BuildContext(WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        bool owns = ClanSection.OwnsFaction(snapshot);
        var held = snapshot.SeatSelections
            .Where(s => s.Seat != viewer.SeatId)
            .SelectMany(s => s.Selected)
            .ToHashSet();

        var byId = new Dictionary<CharacterId, CharacterSnapshot>();
        foreach (var c in snapshot.Characters)
        {
            if (c.IsPlayer && c.Faction == viewer.Faction && c.Body is not { Dead: true }) byId[c.Id] = c;
        }

        var joined = new List<CharacterId>();
        var groups = AvailableSquads(snapshot, owns, held, byId, joined);
        var eligible = new List<CharacterId>();
        var eligibleSet = new HashSet<CharacterId>();
        foreach (var group in groups)
        {
            foreach (var member in group.Members)
            {
                if (!held.Contains(member.Id) && eligibleSet.Add(member.Id)) eligible.Add(member.Id);
            }
        }

        int maxTake = TakeLimit(snapshot, joined.Count);
        return new(groups, held, eligible, eligibleSet, maxTake, joined, _accepting is null ? viewer.DepartedJoined : 0);
    }

    /// <summary>
    /// A player may reclaim their own imports regardless of who controls the squad, without gaining control of its other members.
    /// </summary>
    static List<SquadGroup> AvailableSquads(WorldSnapshot snapshot, bool owns, HashSet<CharacterId> held,
        Dictionary<CharacterId, CharacterSnapshot> byId, List<CharacterId> joined)
    {
        var viewer = snapshot.Viewer;
        var groups = new List<SquadGroup>();
        foreach (var squad in snapshot.PlayerSquads)
        {
            bool controls = squad.ControlledBy(viewer.SeatId, owns);
            var members = new List<CharacterSnapshot>();
            for (int i = 0; i < squad.Members.Count; i++)
            {
                var id = squad.Members[i];
                if (!byId.TryGetValue(id, out var character)) continue;

                int seat = squad.JoinedWithSeats?[i] ?? 0;
                if (seat == viewer.SeatId)
                {
                    joined.Add(id);
                    held.Remove(id);
                }
                else if (seat != 0 || !controls) continue;

                members.Add(character);
            }

            if (members.Count == 0) continue;

            bool delegated = squad.Controllers is { } controllers && controllers.Contains(viewer.SeatId);
            bool exclusive = delegated && squad.Controllers!.Count == 1 && squad.OfflineControllers == 0;
            groups.Add(new(squad, members, delegated, exclusive));
        }

        return groups
            .OrderByDescending(g => g.Exclusive)
            .ThenByDescending(g => g.Delegated)
            .ToList();
    }

    /// <summary>
    /// The normal squad and last-character limits always leave room to reclaim the characters who joined with the viewer.
    /// </summary>
    int TakeLimit(WorldSnapshot snapshot, int joined)
    {
        int squadSize = Math.Max(player.SquadWindows.SquadSizeCap(snapshot), joined);
        int available = Math.Max(joined, snapshot.FactionHeads - 1);
        int maxTake = Math.Min(Math.Min(squadSize, ClanSection.MaxWireMovers), available);
        if (_accepting is { } invite)
        {
            var target = snapshot.HumanFactions.FirstOrDefault(hf => hf.Index == invite.Faction);
            int targetCap = player.SquadWindows.FactionHeadCap(snapshot, invite.Faction, extraMembers: 1);
            int targetMaxSquads = player.SquadWindows.MaxSquadsCap(snapshot);
            int targetRoom = target.SquadCount >= targetMaxSquads ? 0 : Math.Max(0, targetCap - target.CappedHeads);
            maxTake = Math.Min(maxTake, targetRoom);
        }

        return maxTake;
    }

    #endregion
}
