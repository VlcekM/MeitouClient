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
    /// Wire cap on how many characters a clan leave command may carry (<c>CommandGuards.MaxMovers</c>).
    /// </summary>
    const int MaxWireMovers = 64;

    /// <summary>
    /// Whether the Leave faction picker is currently open.
    /// </summary>
    bool _active;

    /// <summary>
    /// The faction the viewer belonged to when the picker opened; leaving or moving closes it.
    /// </summary>
    int _faction = -1;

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
            && snapshot.Players.Count(p => p.Faction == viewer.Faction) >= 2;
    }

    /// <summary>
    /// Whether the picker is open for <paramref name="snapshot"/>; closes itself if the viewer can no longer leave or changed faction.
    /// </summary>
    internal bool IsActive(WorldSnapshot snapshot)
    {
        if (!_active) return false;
        if (CanLeave(snapshot) && snapshot.Viewer.Faction == _faction) return true;

        Close();
        return false;
    }

    /// <summary>
    /// Opens the picker for <paramref name="snapshot"/>, pre-picking delegated squads (or the viewer's selection).
    /// </summary>
    internal void Open(WorldSnapshot snapshot)
    {
        if (!CanLeave(snapshot)) return;

        _active = true;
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
        _faction = -1;
        _picked.Clear();
        Search = "";
    }

    #endregion

    #region Layout

    /// <summary>
    /// Left-column lines: new clan name box, Confirm leave / Cancel buttons, and the character count summary.
    /// </summary>
    internal List<PlayerInterface.HudLine> LeftLines(WorldSnapshot snapshot, string prefix, out int nameLine)
    {
        var context = BuildContext(snapshot);
        PrunePicked(context);

        var lines = new List<PlayerInterface.HudLine>
        {
            new(Loc.Tr("---Leave faction---"), "", PlayerInterface.GreyColour),
            new(Loc.Tr("Your faction"), player.ShownFactionName(snapshot.Viewer.Faction) ?? ""),
            new(Loc.Tr("Clan name"), "", PlayerInterface.GreyColour),
        };

        nameLine = lines.Count;
        lines.Add(new(ClanSection.BoxLabel, Loc.Tr("Confirm leave"), Action: prefix + "leave:confirm", ButtonWidth: ClanSection.ButtonShare,
            Tooltip: Loc.Tr("Leave this faction with the picked characters and found your new clan.")));
        lines.Add(new(ClanSection.BoxLabel, Loc.Tr("Cancel"), Action: prefix + "leave:cancel", ButtonWidth: ClanSection.ButtonShare));

        string count = context.MaxTake > 0
            ? _picked.Count.ToString(CultureInfo.InvariantCulture) + " / " + context.MaxTake.ToString(CultureInfo.InvariantCulture)
            : "0";
        lines.Add(new(Loc.Tr("Taking"), count));

        if (context.MaxTake == 0) lines.Add(new(Loc.Tr("Your faction must keep at least one character."), "", PlayerInterface.GreyColour));
        else if (_picked.Count == 0) lines.Add(new(Loc.Tr("Pick at least one character to take with you."), "", PlayerInterface.GreyColour));

        if (context.Eligible.Count > 0 && context.MaxTake > 0)
        {
            lines.Add(new(ClanSection.BoxLabel, Loc.Tr("Default"), Action: prefix + "leave:default", ButtonWidth: ClanSection.ButtonShare,
                Tooltip: Loc.Tr("Pick your delegated squads, or your selected characters.")));
            lines.Add(new(ClanSection.BoxLabel, Loc.Tr("Clear"), Action: prefix + "leave:clear", ButtonWidth: ClanSection.ButtonShare,
                Tooltip: Loc.Tr("Unpick every character.")));
        }

        return lines;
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
    /// Sends <see cref="ClanLeaveCommand"/> for the picked characters and closes the picker; refuses with a notice when none are picked.
    /// </summary>
    bool Confirm(WorldSnapshot snapshot, string clanName, long tick)
    {
        var context = BuildContext(snapshot);
        PrunePicked(context);

        var ids = context.Eligible.Where(_picked.Contains).Take(context.MaxTake).ToList();
        if (ids.Count == 0)
        {
            string message = context.MaxTake == 0
                ? Loc.Tr("Your faction must keep at least one character.")
                : Loc.Tr("Pick at least one character to take with you.");
            player.Notice(message, false);
            return false;
        }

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
        int MaxTake);

    /// <summary>
    /// Resets <see cref="_picked"/> to living eligible characters in squads delegated to the viewer (exclusive squads first), falling back to the
    /// viewer's currently selected eligible characters when none are delegated.
    /// </summary>
    void PickDefaults(WorldSnapshot snapshot)
    {
        _picked.Clear();
        var context = BuildContext(snapshot);
        if (context.MaxTake <= 0) return;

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

        var groups = new List<SquadGroup>();
        foreach (var squad in snapshot.PlayerSquads)
        {
            if (!squad.ControlledBy(viewer.SeatId, owns)) continue;

            var members = new List<CharacterSnapshot>();
            foreach (var id in squad.Members)
            {
                if (byId.TryGetValue(id, out var character)) members.Add(character);
            }

            if (members.Count == 0) continue;

            bool delegated = squad.Controllers is { } controllers && controllers.Contains(viewer.SeatId);
            bool exclusive = delegated && squad.Controllers!.Count == 1;
            groups.Add(new(squad, members, delegated, exclusive));
        }

        groups = [.. groups.OrderByDescending(g => g.Exclusive).ThenByDescending(g => g.Delegated)];

        var eligible = new List<CharacterId>();
        var eligibleSet = new HashSet<CharacterId>();
        foreach (var group in groups)
        {
            foreach (var member in group.Members)
            {
                if (!held.Contains(member.Id) && eligibleSet.Add(member.Id)) eligible.Add(member.Id);
            }
        }

        int squadSize = player.SquadWindows.SquadLimits?.Invoke()?.MaxSquadSize ?? MaxWireMovers;
        int maxTake = Math.Min(Math.Min(squadSize, MaxWireMovers), Math.Max(0, snapshot.FactionHeads - 1));
        return new(groups, held, eligible, eligibleSet, maxTake);
    }

    #endregion
}
