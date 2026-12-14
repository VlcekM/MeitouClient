using System.Diagnostics;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// What a replica shows of its seat's selection and inspected character before the server's snapshot does (docs/replication.md "Responsiveness"). The
/// commands the player gave (<see cref="SelectCommand"/>, <see cref="InspectCommand"/>) are kept until the server has applied them; the shown frame is
/// the server's with those commands played over its selection by the rules <c>PlayerSystem.Select</c> applies. A command ends when a snapshot of a tick
/// after the one the server read its ping at has come (the server's own selection shows from then on, whatever it says), or on a timeout.
/// </summary>
sealed class SeatEcho
{
    #region Pending

    /// <summary>
    /// The ticks after the one a command's ping was read at that a snapshot must be of before it shows what the server made of the command.
    /// </summary>
    const int AckMargin = 3;

    /// <summary>
    /// A command given and the ping sent after it.
    /// </summary>
    sealed record Echoed(SimCommand Command, uint Ping, long SentAt);

    /// <summary>
    /// The commands not yet shown by the server's snapshots, oldest first.
    /// </summary>
    readonly List<Echoed> _pending = [];

    /// <summary>
    /// Another value whenever what <see cref="Apply"/> returns for a frame has changed.
    /// </summary>
    public long Version { get; private set; }

    /// <summary>
    /// Whether a command is waiting for the server.
    /// </summary>
    public bool Active => _pending.Count > 0;

    /// <summary>
    /// Whether <paramref name="command"/> is one the echo shows (a change of the selection or of the inspected character).
    /// </summary>
    public static bool Echoes(SimCommand command) => command is SelectCommand or InspectCommand;

    /// <summary>
    /// Keeps <paramref name="command"/>, sent just before ping <paramref name="ping"/>, until the server shows it.
    /// </summary>
    public void Add(SimCommand command, uint ping)
    {
        _pending.Add(new Echoed(command, ping, Stopwatch.GetTimestamp()));
        Version++;
    }

    /// <summary>
    /// Lets go of the commands the server has applied: those whose ping was read at a tick the snapshot of <paramref name="serverTick"/> is
    /// <see cref="AckMargin"/> past, or that have waited <paramref name="timeoutSeconds"/>. Returns whether the shown frame changed.
    /// </summary>
    public bool Settle(long serverTick, ReplicaPings pings, double timeoutSeconds)
    {
        int before = _pending.Count;
        while (_pending.Count > 0 && Applied(_pending[0].Ping, _pending[0].SentAt, serverTick, pings, timeoutSeconds)) _pending.RemoveAt(0);

        if (_pending.Count == before) return false;

        Version++;
        return true;
    }

    /// <summary>
    /// Forgets every command (the server's world is another one).
    /// </summary>
    public void Clear()
    {
        if (_pending.Count == 0) return;

        _pending.Clear();
        Version++;
    }

    /// <summary>
    /// Whether the server's snapshots of <paramref name="serverTick"/> show the command preceding <paramref name="ping"/>'s outcome.
    /// </summary>
    public static bool Applied(uint ping, long sentAt, long serverTick, ReplicaPings pings, double timeoutSeconds)
    {
        if (Stopwatch.GetElapsedTime(sentAt).TotalSeconds > timeoutSeconds) return true;

        return pings.TickOf(ping) is { } read && serverTick > read + AckMargin;
    }

    #endregion

    #region Showing

    /// <summary>
    /// The seat's selection and inspected character at a moment: the selected characters in the order they were selected, and the inspected one.
    /// </summary>
    sealed class Facts
    {
        /// <summary>
        /// The selected characters, the first selected first.
        /// </summary>
        public List<CharacterId> Selection { get; } = [];

        /// <summary>
        /// The inspected character, or none.
        /// </summary>
        public CharacterId Inspected { get; set; } = CharacterId.None;
    }

    /// <summary>
    /// <paramref name="frame"/> with its current snapshot showing the pending commands, or the frame itself when none is pending or they change nothing.
    /// A character selected or inspected ahead of the server shows the panels <paramref name="details"/> holds for it.
    /// </summary>
    public ReplicaFrame Apply(ReplicaFrame frame, SeatDetailMemory details)
    {
        if (_pending.Count == 0) return frame;

        var snapshot = frame.Current;
        var facts = FactsOf(snapshot);
        var own = snapshot.Characters.Where(c => c.IsPlayer && c.Faction == snapshot.Viewer.Faction).ToDictionary(c => c.Id);
        foreach (var echoed in _pending) Fold(facts, echoed.Command, own);

        var shown = Patched(snapshot, facts, details);
        return ReferenceEquals(shown, snapshot) ? frame : frame with { Current = shown };
    }

    /// <summary>
    /// What <paramref name="snapshot"/> says of the seat's selection: last selected first for an implicit move.
    /// </summary>
    public IReadOnlyList<CharacterId> OrderedSelection(WorldSnapshot snapshot, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        var facts = new Facts();
        foreach (var selection in snapshot.SeatSelections)
            if (selection.Seat == snapshot.Viewer.SeatId) facts.Selection.AddRange(selection.Selected);

        if (facts.Selection.Count == 0) facts = FactsOf(snapshot);
        foreach (var echoed in _pending) Fold(facts, echoed.Command, own);
        facts.Selection.Reverse();

        return facts.Selection;
    }

    /// <summary>
    /// The current selection and inspection for replaying commands.
    /// </summary>
    static Facts FactsOf(WorldSnapshot snapshot)
    {
        var facts = new Facts();
        foreach (var c in snapshot.Characters)
        {
            if (c.Selected && c.FirstSelected) facts.Selection.Insert(0, c.Id);
            else if (c.Selected) facts.Selection.Add(c.Id);

            if (c.Inspected) facts.Inspected = c.Id;
        }

        return facts;
    }

    /// <summary>
    /// <paramref name="snapshot"/> with its characters' selection flags as <paramref name="facts"/> say, and the panels <paramref name="details"/> holds
    /// on those selected or inspected ahead of the server; characters that already agree are the same objects, and the snapshot itself when all do.
    /// </summary>
    static WorldSnapshot Patched(WorldSnapshot snapshot, Facts facts, SeatDetailMemory details)
    {
        var selected = facts.Selection.ToHashSet();
        var first = facts.Selection.Count > 0 ? facts.Selection[0] : CharacterId.None;
        CharacterSnapshot[]? shown = null;

        for (int i = 0; i < snapshot.Characters.Count; i++)
        {
            var c = snapshot.Characters[i];
            bool isSelected = selected.Contains(c.Id), isFirst = isSelected && c.Id == first, isInspected = c.Id == facts.Inspected;
            if (c.Selected == isSelected && c.FirstSelected == isFirst && c.Inspected == isInspected) continue;

            shown ??= [.. snapshot.Characters];
            var copy = c.Copy();
            (copy.Selected, copy.FirstSelected, copy.Inspected) = (isSelected, isFirst, isInspected);
            if (isSelected || isInspected) details.Fill(c, copy);

            shown[i] = copy;
        }

        return shown is null ? snapshot : snapshot with { Characters = shown };
    }

    #endregion

    #region Rules

    /// <summary>
    /// Plays <paramref name="command"/> over <paramref name="facts"/> as the server's player system does (<c>PlayerSystem.Select</c>,
    /// <c>PlayerSystem.ApplyViewCommand</c>): the same steps in the same order, over the viewer's own characters (<paramref name="own"/>, which the
    /// snapshot shows). What the snapshot cannot say (a squad the player does not lead) the server's answer settles when the command ends.
    /// </summary>
    static void Fold(Facts facts, SimCommand command, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        if (command is InspectCommand inspect) facts.Inspected = inspect.Target;
        else if (command is SelectCommand select) Select(facts, select, own);
    }

    /// <summary>
    /// A selection: alone, added or toggled; the dead are never selected, one that is not the seat's is ignored.
    /// </summary>
    static void Select(Facts facts, SelectCommand select, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        var selection = facts.Selection;
        var candidates = select.Characters.Where(own.ContainsKey).ToArray();
        if (candidates.Length == 0)
        {
            if (select.Clear && !select.Additive && select.Characters.Count == 0) selection.Clear();
            return;
        }

        bool toggleOut = select.Toggle && candidates.Length == 1 && selection.Contains(candidates[0]);
        if (!select.Additive && !toggleOut) selection.Clear();

        var living = candidates.Where(id => own[id].Body is not { Dead: true }).ToArray();
        if (living.Length == 0) return;

        if (select.Toggle && living.Length == 1 && selection.Contains(living[0]))
        {
            if (selection.Count >= 2) selection.Remove(living[0]);
            return;
        }

        facts.Inspected = CharacterId.None;
        if (!select.Additive) selection.Clear();

        foreach (var id in living)
        {
            if (!selection.Contains(id)) selection.Add(id);
        }
    }

    #endregion
}
