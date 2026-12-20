using System.Diagnostics;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Movement.Formations;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// What a replica shows of its seat's local commands before the server's snapshot does (docs/replication.md "Responsiveness"): selection, inspection,
/// character orders, run speed, active squad, squad formation/AI toggles, machine power/repeat/storage priority, and hidden equipment slots. Pending
/// commands are replayed over each server frame until a snapshot past the command's ping tick arrives, or on a timeout.
/// </summary>
sealed class SeatEcho
{
    #region Pending

    /// <summary>
    /// The ticks after the one a command's ping was read at that a snapshot must be of before it shows what the server made of the command.
    /// </summary>
    const int AckMargin = 3;

    /// <summary>
    /// A resolved echoed effect and the ping sent after its command.
    /// </summary>
    sealed record Echoed(object Effect, uint Ping, long SentAt);

    /// <summary>
    /// A resolved toggle-off of a single selected character (<see cref="SelectCommand.Toggle"/>).
    /// </summary>
    sealed record DeselectEffect(CharacterId Character);

    /// <summary>
    /// A resolved <see cref="RunSpeedCommand"/>: the staying-low characters that stand up and the rest set to <see cref="Mode"/>.
    /// </summary>
    sealed record SpeedEffect(IReadOnlyList<CharacterId> StandUp, IReadOnlyList<CharacterId> SetMode, byte Mode);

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
    /// Whether <paramref name="command"/> is one the echo shows ahead of the server's snapshot.
    /// </summary>
    public static bool Echoes(SimCommand command) => command is SelectCommand
        or InspectCommand
        or OrdersCommand
        or RunSpeedCommand
        or ActiveSquadCommand
        or SquadShapeCommand
        or SquadAiCommand
        or SquadFormationCommand
        or HaulReachCommand
        or SetJobHaulReach
        or SetMachinePower
        or RepeatCrafts
        or SetStoragePriority
        or SetStorageShopStock
        or SetSlotHidden;

    /// <summary>
    /// Keeps <paramref name="command"/>, sent just before ping <paramref name="ping"/>, until the server shows it. Relative and toggle commands are
    /// resolved against <paramref name="shown"/> so replaying them over a snapshot that already includes them stays idempotent.
    /// </summary>
    public void Add(SimCommand command, uint ping, WorldSnapshot shown)
    {
        if (Resolve(command, shown) is not { } effect) return;

        _pending.Add(new Echoed(effect, ping, Stopwatch.GetTimestamp()));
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
    /// Pending local edits to one machine's snapshot fields.
    /// </summary>
    sealed class MachinePatch
    {
        /// <summary>
        /// Pending power switch, if changed.
        /// </summary>
        public bool? PowerOn { get; set; }

        /// <summary>
        /// Pending battery draw switch, if changed.
        /// </summary>
        public bool? GetsBattery { get; set; }

        /// <summary>
        /// Pending craft repeat switch, if changed.
        /// </summary>
        public bool? Repeat { get; set; }

        /// <summary>
        /// Pending storage put priority, if changed.
        /// </summary>
        public StoragePriority? PutPriority { get; set; }

        /// <summary>
        /// Pending storage take priority, if changed.
        /// </summary>
        public StoragePriority? TakePriority { get; set; }

        /// <summary>
        /// Pending storage shop stock toggle, if changed.
        /// </summary>
        public bool? ShopStock { get; set; }
    }

    /// <summary>
    /// The seat's echoed state at a moment, starting from a server snapshot and folded forward through pending commands.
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

        /// <summary>
        /// Active squad id.
        /// </summary>
        public int ActiveSquad { get; set; } = -1;

        /// <summary>
        /// Faction squad AI flags.
        /// </summary>
        public SquadAi SquadAi { get; set; }

        /// <summary>
        /// Faction follow formation enum value.
        /// </summary>
        public int FactionFormation { get; set; }

        /// <summary>
        /// Faction Haul to storage reach.
        /// </summary>
        public HaulReach HaulReach { get; set; }

        /// <summary>
        /// Echoed character order flags by character id.
        /// </summary>
        public Dictionary<CharacterId, CharacterOrders> Orders { get; } = [];

        /// <summary>
        /// Echoed character run speed modes by character id.
        /// </summary>
        public Dictionary<CharacterId, byte> RunSpeed { get; } = [];

        /// <summary>
        /// Echoed <see cref="BodyStatus.StayingLow"/> overrides by character id.
        /// </summary>
        public Dictionary<CharacterId, bool> StayingLow { get; } = [];

        /// <summary>
        /// Echoed hidden equipment slot toggles by character id and section name.
        /// </summary>
        public Dictionary<CharacterId, Dictionary<string, bool>> HiddenSlots { get; } = [];

        /// <summary>
        /// Echoed per-job Haul to storage overrides by character id and job index.
        /// </summary>
        public Dictionary<CharacterId, Dictionary<int, HaulReach?>> JobHaulReaches { get; } = [];

        /// <summary>
        /// Echoed squad shape and leader-ahead overrides by squad id.
        /// </summary>
        public Dictionary<int, (FormationShape Shape, bool LeaderAhead)> SquadShapes { get; } = [];

        /// <summary>
        /// Echoed machine state patches by site id.
        /// </summary>
        public Dictionary<string, MachinePatch> Machines { get; } = [];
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
        var own = OwnCharacters(snapshot);
        foreach (var echoed in _pending) Fold(facts, echoed.Effect, snapshot, own);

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
        foreach (var echoed in _pending)
        {
            if (echoed.Effect is SelectCommand select) Select(facts, select, snapshot, own);
            else if (echoed.Effect is DeselectEffect deselect) Deselect(facts, deselect);
            else if (echoed.Effect is InspectCommand inspect) facts.Inspected = inspect.Target;
        }

        facts.Selection.Reverse();
        return facts.Selection;
    }

    /// <summary>
    /// The current echoed facts seeded from <paramref name="snapshot"/> for replaying commands.
    /// </summary>
    static Facts FactsOf(WorldSnapshot snapshot)
    {
        var facts = new Facts
        {
            ActiveSquad = snapshot.ActiveSquad,
            SquadAi = snapshot.SquadAi,
            FactionFormation = snapshot.FactionFormation,
            HaulReach = snapshot.HaulReach,
        };

        foreach (var c in snapshot.Characters)
        {
            if (c.Selected && c.FirstSelected) facts.Selection.Insert(0, c.Id);
            else if (c.Selected) facts.Selection.Add(c.Id);

            if (c.Inspected) facts.Inspected = c.Id;
        }

        return facts;
    }

    /// <summary>
    /// <paramref name="snapshot"/> patched with all echoed changes in <paramref name="facts"/>, keeping unchanged objects identical.
    /// </summary>
    static WorldSnapshot Patched(WorldSnapshot snapshot, Facts facts, SeatDetailMemory details)
    {
        var characters = PatchCharacters(snapshot, facts, details);
        var squads = PatchSquads(snapshot, facts);
        var machines = PatchMachines(snapshot, facts);

        bool topChanged = facts.ActiveSquad != snapshot.ActiveSquad
            || facts.SquadAi != snapshot.SquadAi
            || facts.FactionFormation != snapshot.FactionFormation
            || facts.HaulReach != snapshot.HaulReach;

        if (characters is null && squads is null && machines is null && !topChanged) return snapshot;

        return snapshot with
        {
            Characters = characters ?? snapshot.Characters,
            PlayerSquads = squads ?? snapshot.PlayerSquads,
            Machines = machines ?? snapshot.Machines,
            ActiveSquad = facts.ActiveSquad,
            SquadAi = facts.SquadAi,
            FactionFormation = facts.FactionFormation,
            HaulReach = facts.HaulReach,
        };
    }

    /// <summary>
    /// Patches character selection, panels, orders, run speed, staying-low posture, and hidden equipment slots.
    /// </summary>
    static CharacterSnapshot[]? PatchCharacters(WorldSnapshot snapshot, Facts facts, SeatDetailMemory details)
    {
        var selected = facts.Selection.ToHashSet();
        var first = facts.Selection.Count > 0 ? facts.Selection[0] : CharacterId.None;
        CharacterSnapshot[]? shown = null;

        for (int i = 0; i < snapshot.Characters.Count; i++)
        {
            var c = snapshot.Characters[i];
            bool isSelected = selected.Contains(c.Id), isFirst = isSelected && c.Id == first, isInspected = c.Id == facts.Inspected;
            bool selectChanged = c.Selected != isSelected || c.FirstSelected != isFirst || c.Inspected != isInspected;
            bool hasOrders = facts.Orders.TryGetValue(c.Id, out var orders) && orders != c.Orders;
            bool hasSpeed = facts.RunSpeed.TryGetValue(c.Id, out var speed) && speed != c.RunSpeed;
            bool hasLow = facts.StayingLow.TryGetValue(c.Id, out var low) && c.Body is { } b && b.StayingLow != low;
            bool hasHidden = facts.HiddenSlots.TryGetValue(c.Id, out var hiddenMap);
            bool hasJobReach = facts.JobHaulReaches.TryGetValue(c.Id, out var jobReachMap);

            if (!selectChanged && !hasOrders && !hasSpeed && !hasLow && !hasHidden && !hasJobReach) continue;

            shown ??= [.. snapshot.Characters];
            var copy = c.Copy();
            (copy.Selected, copy.FirstSelected, copy.Inspected) = (isSelected, isFirst, isInspected);
            if (isSelected || isInspected) details.Fill(c, copy);

            if (hasOrders) copy.Orders = orders;
            if (hasSpeed) copy.RunSpeed = speed;
            if (hasLow && copy.Body is { } body) copy.Body = body with { StayingLow = low };
            if (hasHidden) copy.HiddenSlots = ApplyHiddenSlots(copy.HiddenSlots, hiddenMap!);
            if (hasJobReach) copy.Jobs = ApplyJobHaulReaches(copy.Jobs, jobReachMap!);

            shown[i] = copy;
        }

        return shown;
    }

    /// <summary>
    /// Applies pending per-job Haul to storage overrides on top of <paramref name="current"/>.
    /// </summary>
    static IReadOnlyList<PermaJob> ApplyJobHaulReaches(IReadOnlyList<PermaJob> current, Dictionary<int, HaulReach?> overrides)
    {
        PermaJob[]? patched = null;
        foreach (var (index, reach) in overrides)
        {
            if ((uint)index >= (uint)current.Count) continue;

            var job = current[index];
            if (!PermaJobs.HasHaulReach(job.Type) || job.HaulReach == reach) continue;

            patched ??= [.. current];
            patched[index] = job with { HaulReach = reach };
        }

        return patched ?? current;
    }

    /// <summary>
    /// Applies pending hidden-slot toggles on top of <paramref name="current"/>.
    /// </summary>
    static IReadOnlyList<string> ApplyHiddenSlots(IReadOnlyList<string> current, Dictionary<string, bool> toggles)
    {
        List<string>? updated = null;
        foreach (var (section, hidden) in toggles)
        {
            var list = updated ?? [.. current];
            int idx = list.IndexOf(section);
            if (hidden && idx < 0)
            {
                list.Add(section);
                updated = list;
            }
            else if (!hidden && idx >= 0)
            {
                list.RemoveAt(idx);
                updated = list;
            }
        }

        return updated ?? current;
    }

    /// <summary>
    /// Patches squad formation shape and leader-ahead flags when echoed.
    /// </summary>
    static SquadView[]? PatchSquads(WorldSnapshot snapshot, Facts facts)
    {
        if (facts.SquadShapes.Count == 0) return null;

        SquadView[]? shown = null;
        for (int i = 0; i < snapshot.PlayerSquads.Count; i++)
        {
            var s = snapshot.PlayerSquads[i];
            if (!facts.SquadShapes.TryGetValue(s.Id, out var shape)) continue;
            if (s.Shape == shape.Shape && s.LeaderAhead == shape.LeaderAhead) continue;

            shown ??= [.. snapshot.PlayerSquads];
            shown[i] = s with { Shape = shape.Shape, LeaderAhead = shape.LeaderAhead };
        }

        return shown;
    }

    /// <summary>
    /// Patches machine power, wind power, craft repeat, and storage priorities when echoed.
    /// </summary>
    static MachineSnapshot[]? PatchMachines(WorldSnapshot snapshot, Facts facts)
    {
        if (facts.Machines.Count == 0) return null;

        MachineSnapshot[]? shown = null;
        for (int i = 0; i < snapshot.Machines.Count; i++)
        {
            var m = snapshot.Machines[i];
            if (!facts.Machines.TryGetValue(m.Site, out var patch)) continue;

            var updated = ApplyMachinePatch(m, patch);
            if (ReferenceEquals(updated, m)) continue;

            shown ??= [.. snapshot.Machines];
            shown[i] = updated;
        }

        return shown;
    }

    /// <summary>
    /// Applies <paramref name="patch"/> to <paramref name="m"/>, returning <paramref name="m"/> unchanged if nothing differs.
    /// </summary>
    static MachineSnapshot ApplyMachinePatch(MachineSnapshot m, MachinePatch patch)
    {
        var power = m.Power;
        if (power is { } p)
        {
            bool powerOn = patch.PowerOn ?? p.PowerOn;
            bool getsBattery = patch.GetsBattery is { } b && p.Kind == PowerKind.Consumer ? b : p.GetsBattery;
            if (powerOn != p.PowerOn || getsBattery != p.GetsBattery) power = p with { PowerOn = powerOn, GetsBattery = getsBattery };
        }

        var wind = m.Wind;
        if (wind is { } w && patch.PowerOn is { } windOn && windOn != w.PowerOn)
            wind = w with { PowerOn = windOn };

        var craft = m.Craft;
        if (craft is { } c && patch.Repeat is { } repeat && repeat != c.Repeat)
            craft = c with { Repeat = repeat };

        var put = m.IsStorage && patch.PutPriority is { } putP ? putP : m.PutPriority;
        var take = m.IsStorage && patch.TakePriority is { } takeP ? takeP : m.TakePriority;
        var shopStock = m.IsStorage && patch.ShopStock is { } shop ? shop : m.ShopStock;

        if (Nullable.Equals(power, m.Power) && Nullable.Equals(wind, m.Wind) && ReferenceEquals(craft, m.Craft)
            && put == m.PutPriority && take == m.TakePriority && shopStock == m.ShopStock)
            return m;

        return m with { Power = power, Wind = wind, Craft = craft, PutPriority = put, TakePriority = take, ShopStock = shopStock };
    }

    #endregion

    #region Rules

    /// <summary>
    /// Resolves relative and toggle commands against <paramref name="shown"/> into an idempotent effect (null when the command is a no-op).
    /// </summary>
    static object? Resolve(SimCommand command, WorldSnapshot shown) => command switch
    {
        ActiveSquadCommand active => ResolveActiveSquad(active, shown),
        SelectCommand { Toggle: true } select => ResolveToggleSelect(select, shown),
        OrdersCommand orders => ResolveOrders(orders, shown),
        RunSpeedCommand speed => ResolveRunSpeed(speed, shown),
        _ => command,
    };

    /// <summary>
    /// Resolves a Tab next-squad cycle (<see cref="ActiveSquadCommand.Squad"/> &lt; 0) to its concrete squad id against <paramref name="shown"/>.
    /// </summary>
    static ActiveSquadCommand? ResolveActiveSquad(ActiveSquadCommand active, WorldSnapshot shown)
    {
        if (active.Squad >= 0) return active;

        int next = NextActiveSquad(shown.ActiveSquad, shown);
        return next >= 0 ? active with { Squad = next } : null;
    }

    /// <summary>
    /// Resolves a toggle selection against <paramref name="shown"/> into an idempotent select or deselect.
    /// </summary>
    static object? ResolveToggleSelect(SelectCommand select, WorldSnapshot shown)
    {
        var own = OwnCharacters(shown);
        var facts = FactsOf(shown);
        var candidates = select.Characters.Where(own.ContainsKey).ToArray();
        if (candidates.Length == 0)
            return select.Clear && !select.Additive && select.Characters.Count == 0 ? select with { Toggle = false } : null;

        bool toggleOut = candidates.Length == 1 && facts.Selection.Contains(candidates[0]);
        var living = candidates.Where(id => own[id].Body is not { Dead: true }).ToArray();
        if (living.Length == 0) return !select.Additive && !toggleOut ? select with { Toggle = false } : null;

        if (living.Length == 1 && facts.Selection.Contains(living[0]))
            return facts.Selection.Count >= 2 ? new DeselectEffect(living[0]) : null;

        return select with { Toggle = false };
    }

    /// <summary>
    /// Resolves an <see cref="OrdersCommand"/>'s targets and optional toggle bit against <paramref name="shown"/> so replaying it is idempotent.
    /// </summary>
    static OrdersCommand? ResolveOrders(OrdersCommand orders, WorldSnapshot shown)
    {
        var own = OwnCharacters(shown);
        var targets = Targets(FactsOf(shown), orders.Characters, own);
        if (targets.Count == 0) return null;

        bool on = orders.On ?? (own[targets[0]].Orders & orders.Order) == 0;
        return orders with { Characters = targets, On = on };
    }

    /// <summary>
    /// Resolves a relative <see cref="RunSpeedCommand"/> against <paramref name="shown"/> into its concrete stand-up and target speed mode.
    /// </summary>
    static SpeedEffect? ResolveRunSpeed(RunSpeedCommand speed, WorldSnapshot shown)
    {
        var own = OwnCharacters(shown);
        var targets = Targets(FactsOf(shown), speed.Characters, own);
        if (targets.Count == 0) return null;

        int step = speed.Step;
        foreach (var id in targets)
        {
            if (own[id].Body is { StayingLow: true, Crawling: false }) step = 0;
        }

        byte mode = (byte)(((own[targets[0]].RunSpeed + step) % SpeedMode.Count + SpeedMode.Count) % SpeedMode.Count);
        List<CharacterId> standUp = [];
        List<CharacterId> setMode = [];
        foreach (var id in targets)
        {
            if (own[id].Body is { StayingLow: true, Crawling: false }) standUp.Add(id);
            else setMode.Add(id);
        }

        return new SpeedEffect(standUp, setMode, mode);
    }

    /// <summary>
    /// Plays <paramref name="effect"/> over <paramref name="facts"/> by the server's exact rules (<c>PlayerSystem</c>, <c>Orders.Apply</c>,
    /// <c>SquadManagement</c>, <c>ProductionSystem</c>).
    /// </summary>
    static void Fold(Facts facts, object effect, WorldSnapshot snapshot, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        switch (effect)
        {
            case InspectCommand inspect:
                facts.Inspected = inspect.Target;
                break;
            case SelectCommand select:
                Select(facts, select, snapshot, own);
                break;
            case DeselectEffect deselect:
                Deselect(facts, deselect);
                break;
            case OrdersCommand orders:
                ApplyOrders(facts, orders, own);
                break;
            case SpeedEffect speed:
                ApplyRunSpeed(facts, speed, own);
                break;
            case ActiveSquadCommand active:
                ApplyActiveSquad(facts, active, snapshot);
                break;
            case SquadShapeCommand shape:
                ApplySquadShape(facts, shape, snapshot);
                break;
            case SquadAiCommand ai:
                facts.SquadAi = ai.On ? facts.SquadAi | ai.Option : facts.SquadAi & ~ai.Option;
                break;
            case SquadFormationCommand formation:
                facts.FactionFormation = (int)formation.Formation;
                break;
            case HaulReachCommand reach:
                if (Enum.IsDefined(reach.Reach)) facts.HaulReach = reach.Reach;
                break;
            case SetJobHaulReach jobReach:
                ApplyJobHaulReach(facts, jobReach, own);
                break;
            case SetMachinePower power:
                ApplyMachinePower(facts, power, snapshot);
                break;
            case RepeatCrafts repeat:
                ApplyRepeatCrafts(facts, repeat, snapshot);
                break;
            case SetStoragePriority priority:
                ApplyStoragePriority(facts, priority, snapshot);
                break;
            case SetStorageShopStock shopStock:
                ApplyStorageShopStock(facts, shopStock, snapshot);
                break;
            case SetSlotHidden hidden:
                ApplySlotHidden(facts, hidden, own);
                break;
        }
    }

    /// <summary>
    /// Records an echoed per-job Haul to storage override for an own character.
    /// </summary>
    static void ApplyJobHaulReach(Facts facts, SetJobHaulReach set, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        if (set.Reach is { } reach && !Enum.IsDefined(reach)) return;
        if (!own.ContainsKey(set.Character)) return;

        if (!facts.JobHaulReaches.TryGetValue(set.Character, out var map))
            facts.JobHaulReaches[set.Character] = map = [];
        map[set.Index] = set.Reach;
    }

    /// <summary>
    /// A selection: alone or added; the dead are never selected, one that is not the seat's is ignored, and a non-additive pick switches the active squad.
    /// </summary>
    static void Select(Facts facts, SelectCommand select, WorldSnapshot snapshot, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        var selection = facts.Selection;
        var candidates = select.Characters.Where(own.ContainsKey).ToArray();
        if (candidates.Length == 0)
        {
            if (select.Clear && !select.Additive && select.Characters.Count == 0) selection.Clear();
            return;
        }

        if (!select.Additive) selection.Clear();

        var living = candidates.Where(id => own[id].Body is not { Dead: true }).ToArray();
        if (living.Length == 0) return;

        facts.Inspected = CharacterId.None;
        foreach (var id in living)
        {
            if (!selection.Contains(id)) selection.Add(id);
        }

        if (!select.Additive && own[living[0]].SquadId is var squadId && squadId >= 0)
        {
            foreach (var squad in snapshot.PlayerSquads)
            {
                if (squad.Id != squadId) continue;
                facts.ActiveSquad = squadId;
                break;
            }
        }
    }

    /// <summary>
    /// Removes one character from the selection when at least two remain, idempotently.
    /// </summary>
    static void Deselect(Facts facts, DeselectEffect deselect)
    {
        if (facts.Selection.Count >= 2) facts.Selection.Remove(deselect.Character);
    }

    /// <summary>
    /// Mirrors <c>Orders.Apply</c> for a resolved <see cref="OrdersCommand"/>: sets order bits and stands up one staying low when Sneak turns off.
    /// </summary>
    static void ApplyOrders(Facts facts, OrdersCommand set, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        bool? on = set.On;
        foreach (var id in Targets(facts, set.Characters, own))
        {
            var current = facts.Orders.TryGetValue(id, out var existing) ? existing : own[id].Orders;
            on ??= (current & set.Order) == 0;
            facts.Orders[id] = Simulation.Player.Orders.After(current, set.Order, on.Value);
            if ((set.Order & CharacterOrders.Sneak) != 0 && !on.Value && own[id].Body is not null)
                facts.StayingLow[id] = false;
        }
    }

    /// <summary>
    /// Mirrors <c>Orders.Apply</c> for a resolved <see cref="SpeedEffect"/>: stands up characters that were staying low and sets speed on the rest.
    /// </summary>
    static void ApplyRunSpeed(Facts facts, SpeedEffect speed, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        foreach (var id in speed.StandUp)
        {
            if (own.TryGetValue(id, out var c) && c.Body is { Crawling: false }) facts.StayingLow[id] = false;
        }

        foreach (var id in speed.SetMode)
        {
            if (own.ContainsKey(id)) facts.RunSpeed[id] = speed.Mode;
        }
    }

    /// <summary>
    /// Mirrors <c>SquadManagement</c> for a resolved <see cref="ActiveSquadCommand"/>.
    /// </summary>
    static void ApplyActiveSquad(Facts facts, ActiveSquadCommand active, WorldSnapshot snapshot)
    {
        if (facts.ActiveSquad == active.Squad) return;

        bool owns = ClanSection.OwnsFaction(snapshot);
        int seat = snapshot.Viewer.SeatId;
        foreach (var squad in snapshot.PlayerSquads)
        {
            if (squad.Id == active.Squad && squad.ControlledBy(seat, owns))
            {
                facts.ActiveSquad = squad.Id;
                SquadManagement.SelectOnSwitch(snapshot.Viewer.Mode, facts.Selection, squad.Members);
                return;
            }
        }
    }

    /// <summary>
    /// The next controllable squad with members after <paramref name="activeSquad"/> in <paramref name="snapshot"/>'s order, or -1 if none.
    /// </summary>
    static int NextActiveSquad(int activeSquad, WorldSnapshot snapshot)
    {
        var squads = snapshot.PlayerSquads;
        if (squads.Count < 2) return -1;

        bool owns = ClanSection.OwnsFaction(snapshot);
        int seat = snapshot.Viewer.SeatId;
        int at = -1;
        for (int i = 0; i < squads.Count; i++)
        {
            if (squads[i].Id != activeSquad) continue;
            at = i;
            break;
        }

        for (int k = 1; k < squads.Count; k++)
        {
            var next = squads[(at + k + squads.Count) % squads.Count];
            if (next.Members.Count > 0 && next.ControlledBy(seat, owns)) return next.Id;
        }

        return -1;
    }

    /// <summary>
    /// Mirrors <c>SquadManagement.Reshape</c> for <see cref="SquadShapeCommand"/>.
    /// </summary>
    static void ApplySquadShape(Facts facts, SquadShapeCommand shape, WorldSnapshot snapshot)
    {
        bool owns = ClanSection.OwnsFaction(snapshot);
        int seat = snapshot.Viewer.SeatId;
        foreach (var squad in snapshot.PlayerSquads)
        {
            if (squad.Id != shape.Squad || !squad.ControlledBy(seat, owns)) continue;

            var current = facts.SquadShapes.TryGetValue(squad.Id, out var prev) ? prev : (squad.Shape, squad.LeaderAhead);
            var nextShape = shape.Shape is { } chosen && Enum.IsDefined(chosen) ? chosen : current.Shape;
            bool nextAhead = shape.LeaderAhead ?? current.LeaderAhead;
            facts.SquadShapes[squad.Id] = (nextShape, nextAhead);
            return;
        }
    }

    /// <summary>
    /// Mirrors <c>ProductionSystem</c> for <see cref="SetMachinePower"/> when the site is owned by the viewer's faction.
    /// </summary>
    static void ApplyMachinePower(Facts facts, SetMachinePower set, WorldSnapshot snapshot)
    {
        if (!OwnsSite(snapshot, set.Site)) return;

        var patch = PatchFor(facts, set.Site);
        if (set.PowerOn is { } on) patch.PowerOn = on;
        if (set.GetsBattery is { } battery) patch.GetsBattery = battery;
    }

    /// <summary>
    /// Mirrors <c>ProductionSystem</c> for <see cref="RepeatCrafts"/>.
    /// </summary>
    static void ApplyRepeatCrafts(Facts facts, RepeatCrafts repeat, WorldSnapshot snapshot)
    {
        foreach (var m in snapshot.Machines)
        {
            if (m.Site != repeat.Site || m.Craft is null) continue;

            PatchFor(facts, repeat.Site).Repeat = repeat.Repeat;
            return;
        }
    }

    /// <summary>
    /// Mirrors <c>ProductionSystem.SetStoragePriority</c> for <see cref="SetStoragePriority"/>.
    /// </summary>
    static void ApplyStoragePriority(Facts facts, SetStoragePriority set, WorldSnapshot snapshot)
    {
        if (!Enum.IsDefined(set.Level) || !Enum.IsDefined(set.Use)) return;
        if (!OwnsSite(snapshot, set.Site)) return;

        var patch = PatchFor(facts, set.Site);
        if (set.Use == StorageUse.Put) patch.PutPriority = set.Level;
        else if (set.Use == StorageUse.Take) patch.TakePriority = set.Level;
    }

    /// <summary>
    /// Mirrors <c>ProductionSystem.SetStorageShopStock</c> for <see cref="SetStorageShopStock"/>.
    /// </summary>
    static void ApplyStorageShopStock(Facts facts, SetStorageShopStock set, WorldSnapshot snapshot)
    {
        if (!OwnsSite(snapshot, set.Site)) return;

        PatchFor(facts, set.Site).ShopStock = set.ShopStock;
    }

    /// <summary>
    /// Mirrors <c>PlayerSystem</c> for <see cref="SetSlotHidden"/>.
    /// </summary>
    static void ApplySlotHidden(Facts facts, SetSlotHidden toggle, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        if (!own.ContainsKey(toggle.Character) || !InventoryCommands.IsHideableSlot(toggle.Section)) return;

        if (!facts.HiddenSlots.TryGetValue(toggle.Character, out var map))
            facts.HiddenSlots[toggle.Character] = map = [];

        map[toggle.Section] = toggle.Hidden;
    }

    /// <summary>
    /// The own characters addressed by a command: its list when non-empty, else the current echoed selection.
    /// </summary>
    static List<CharacterId> Targets(Facts facts, IReadOnlyList<CharacterId> list, Dictionary<CharacterId, CharacterSnapshot> own)
    {
        var source = list.Count == 0 ? (IReadOnlyList<CharacterId>)facts.Selection : list;
        var result = new List<CharacterId>(source.Count);
        foreach (var id in source)
        {
            if (own.ContainsKey(id)) result.Add(id);
        }

        return result;
    }

    /// <summary>
    /// The viewer's faction's player characters (and non-player characters while admin NPC control is on) in <paramref name="snapshot"/> by id.
    /// </summary>
    static Dictionary<CharacterId, CharacterSnapshot> OwnCharacters(WorldSnapshot snapshot) =>
        snapshot.Characters
            .Where(c => c.IsPlayer ? c.Faction == snapshot.Viewer.Faction : snapshot.Viewer.ControlNpcs)
            .ToDictionary(c => c.Id);

    /// <summary>
    /// Gets or creates the <see cref="MachinePatch"/> for <paramref name="site"/>.
    /// </summary>
    static MachinePatch PatchFor(Facts facts, string site)
    {
        if (!facts.Machines.TryGetValue(site, out var patch))
            facts.Machines[site] = patch = new MachinePatch();

        return patch;
    }

    /// <summary>
    /// Whether <paramref name="site"/> is owned by the viewer's faction according to <paramref name="snapshot"/>.
    /// </summary>
    static bool OwnsSite(WorldSnapshot snapshot, string site)
    {
        int faction = snapshot.Viewer.Faction;
        foreach (var b in snapshot.Buildings)
            if (b.Id == site) return b.Owner == faction && b.Complete;
        foreach (var w in snapshot.WorkSites)
            if (w.Id == site) return w.Owner == faction;

        return snapshot.InspectedOwnMachine == site;
    }

    #endregion
}
