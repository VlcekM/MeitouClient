using System.Numerics;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// Takes the characters of players who are not there out of a server's world, and puts them back when one of them returns (docs/simulation.md
/// "Logging off", <b>Engine</b>). On server load (<see cref="DepartOnLoad"/>), every unattended living character that is not carried or imprisoned
/// leaves before tick 1 so offline players' squads are never exposed after a restart or crash. On disconnect (<see cref="DepartImmediate"/>) and on
/// the population's check (<see cref="Step"/>), an unattended character leaves immediately once it may: it is not carried, held in a cage or fighting,
/// its combat logout timer (<see cref="ServerScaling.LogoutSeconds"/>) has expired, nobody outside its faction fights it, and no awake character that
/// regards it as an enemy aims a task at it or stands within <see cref="DangerRadius"/>. One that left is <see cref="CharacterCold.Departed"/>:
/// suspended every tick (<see cref="OfflineProtection"/>), so nothing reaches, targets or ages it, and left out of what is published. One that may
/// not leave stays in the world as it is, its hunger alone stopped (<see cref="Unattended"/>).
/// </summary>
sealed class OfflineDepartures
{
    #region State

    /// <summary>
    /// How near an awake character sharing the same place (<see cref="SightMap.SharePlace"/>) that regards one as an enemy keeps it in the world:
    /// the indoor sight range (500 units).
    /// </summary>
    public const float DangerRadius = SightMap.IndoorSight;

    /// <summary>
    /// The characters out of the world.
    /// </summary>
    readonly List<CharacterId> _gone = [];

    /// <summary>
    /// The slots of the characters that would leave at this look if nothing threatens them.
    /// </summary>
    readonly List<int> _waiting = [];

    /// <summary>
    /// Membership set mirroring <see cref="_waiting"/> for O(1) direct combat/aim threat lookups.
    /// </summary>
    readonly HashSet<int> _waitingSet = [];

    /// <summary>
    /// The slots among <see cref="_waiting"/> that someone threatens at this look.
    /// </summary>
    readonly HashSet<int> _threatened = [];

    /// <summary>
    /// The slots collected to depart at the current look.
    /// </summary>
    readonly List<int> _ready = [];

    /// <summary>
    /// Whether a present player commands each squad asked about at this look, by squad id.
    /// </summary>
    readonly Dictionary<int, bool> _attended = [];

    /// <summary>
    /// Currently played seats grouped by faction index during a look, avoiding O(seats) scans per departed or waiting character.
    /// </summary>
    readonly Dictionary<int, List<PlayerSeat>> _playedSeatsByFaction = [];

    /// <summary>
    /// Reusable seat-list pool backing <see cref="_playedSeatsByFaction"/>.
    /// </summary>
    readonly List<List<PlayerSeat>> _seatPool = [];

    /// <summary>
    /// Number of lists in <see cref="_seatPool"/> currently assigned to <see cref="_playedSeatsByFaction"/>.
    /// </summary>
    int _seatPoolUsed;

    /// <summary>
    /// The ids of the squads without a present player as of the last look; replaced whole, so any thread reads it.
    /// </summary>
    HashSet<int> _unattended = [];

    /// <summary>
    /// The characters out of the world by faction and the member who brought them, while <see cref="KeepJoined"/> holds; null otherwise.
    /// </summary>
    Dictionary<(int Faction, string Member), int>? _joined;

    /// <summary>
    /// Whether any character is out of the world.
    /// </summary>
    public bool Any => _gone.Count > 0;

    /// <summary>
    /// Whether no present player commanded the squad of <paramref name="cold"/> at the last look: a character still in the world whose hunger
    /// stands still until one does. Any thread.
    /// </summary>
    public bool Unattended(CharacterCold cold) => cold.SquadId >= 0 && Volatile.Read(ref _unattended).Contains(cold.SquadId);

    #endregion

    #region Entry points

    /// <summary>
    /// Unloads every unattended living human character at server load (before tick 1), regardless of combat state or nearby enemies, while leaving
    /// carried and imprisoned characters in place.
    /// </summary>
    internal void DepartOnLoad(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var unattended = new HashSet<int>();
        BuildPlayedSeats(world);

        // Two passes: if an offline player is carrying another offline player, letting go in pass 1 lets the carried player depart in pass 2.
        bool dropped;
        do
        {
            dropped = false;
            for (int i = 0; i < prev.Length; i++)
            {
                if (!prev[i].Alive || table.Cold(i) is not { IsPlayer: true, DiedTick: < 0, Departed: false } cold) continue;
                if (IsAttended(world, cold)) continue;

                unattended.Add(cold.SquadId);
                if (!cold.CarriedBy.IsNone || cold.IsImprisoned) continue;

                var carried = cold.Carrying;
                bool hadPlayerLoad = !carried.IsNone && Kept(table, carried) is { IsPlayer: true };
                Leave(world, i, cold);
                if (!cold.Departed) continue;

                table.SyncPrevious(i);
                if (hadPlayerLoad && !carried.IsNone)
                {
                    table.SyncPrevious(carried.Slot);
                    dropped = true;
                }
            }
        }
        while (dropped);

        Volatile.Write(ref _unattended, unattended);
    }

    /// <summary>
    /// One look, in the population's check: the departed whose player is back return, then each character without one leaves when it may.
    /// </summary>
    public void Step(World world, PopulationData data, ServerScaling server)
    {
        BuildPlayedSeats(world);
        ReturnCore(world);
        CollectReady(world, data, server, useGrid: true);
        ApplyReady(world);
    }

    /// <summary>
    /// Immediately departs unattended characters that may leave right now (between ticks, e.g. on client disconnect). Returns true when any
    /// character departed (the caller's operator step republishes the snapshot).
    /// </summary>
    internal bool DepartImmediate(World world, PopulationData data, ServerScaling server)
    {
        BuildPlayedSeats(world);
        CollectReady(world, data, server, useGrid: false);
        if (_ready.Count == 0) return false;

        world.RunOperatorStep(() => ApplyReady(world));
        return true;
    }

    /// <summary>
    /// Members missing from the picker who will nevertheless return with the player on leaving a clan. Any thread.
    /// </summary>
    internal int JoinedCount(World world, PlayerSeat seat)
    {
        var joined = Volatile.Read(ref _joined) ?? CountJoined(world);
        return joined.GetValueOrDefault((seat.Faction.Index, seat.MemberKey));
    }

    /// <summary>
    /// Counts for every seat at once what <see cref="JoinedCount"/> answers until <see cref="ForgetJoined"/>; nothing may leave or return between.
    /// </summary>
    internal void KeepJoined(World world) => Volatile.Write(ref _joined, CountJoined(world));

    /// <summary>
    /// Ends <see cref="KeepJoined"/>: the world may change again.
    /// </summary>
    internal void ForgetJoined() => Volatile.Write(ref _joined, null);

    /// <summary>
    /// Puts back each departed character a present player commands again, and forgets the ones that are gone from the table or dead; returns true
    /// when any character returned.
    /// </summary>
    internal bool Return(World world)
    {
        BuildPlayedSeats(world);
        return ReturnCore(world);
    }

    /// <summary>
    /// Returns departed characters using the pre-built <see cref="_playedSeatsByFaction"/> index.
    /// </summary>
    bool ReturnCore(World world)
    {
        bool returned = false;
        var table = world.Characters;
        for (int g = _gone.Count - 1; g >= 0; g--)
        {
            var id = _gone[g];
            var cold = Kept(table, id);
            if (cold is { Departed: true })
            {
                if (cold.IsPlayer && cold.DiedTick < 0 && !IsAttended(world, cold)) continue;
                if (CarrierOf(table, cold) is { Departed: true }) continue;
            }

            if (cold is not null)
            {
                returned |= cold.Departed;
                cold.Departed = false;
            }

            _gone.RemoveAt(g);
        }

        return returned;
    }

    /// <summary>
    /// Whether the character's own state lets it leave: not carried, not held in a cage or a restraint, not in a fight.
    /// </summary>
    internal static bool MayLeave(CharacterCold cold) => cold.CarriedBy.IsNone && !cold.IsImprisoned && !cold.InCombat;

    /// <summary>
    /// Whether <paramref name="cold"/> is still inside the combat logout timer (<see cref="ServerScaling.LogoutSeconds"/>).
    /// </summary>
    internal static bool InCombatTimer(World world, ServerScaling server, CharacterCold cold)
    {
        if (server.LogoutSeconds <= 0) return false;
        if (cold.InCombat) return true;
        if (cold.CombatEndedTick == long.MinValue) return false;

        return (world.Tick - cold.CombatEndedTick) * world.TickSeconds < server.LogoutSeconds;
    }

    /// <summary>
    /// The player character carrying this NPC. Both handles must still resolve to each other. A player never leaves with another player.
    /// </summary>
    internal static CharacterCold? CarrierOf(CharacterTable table, CharacterCold body)
    {
        if (body.IsPlayer || body.CarriedBy.IsNone || Kept(table, body.CarriedBy) is not { IsPlayer: true } carrier) return null;

        return Kept(table, carrier.Carrying) == body ? carrier : null;
    }

    #endregion

    #region Departure checks

    /// <summary>
    /// Scans unattended living human characters, refreshes combat timers for active threats, and fills <see cref="_ready"/> with the slots that can
    /// depart right now. Reads only <see cref="CharacterTable.Previous"/>.
    /// </summary>
    void CollectReady(World world, PopulationData data, ServerScaling server, bool useGrid)
    {
        _ready.Clear();
        FindWaiting(world);
        if (_waiting.Count == 0) return;

        FindThreatened(world, data, useGrid);
        foreach (int slot in _waiting)
        {
            var cold = world.Characters.Cold(slot)!;
            if (!_threatened.Contains(slot) && !InCombatTimer(world, server, cold)) _ready.Add(slot);
        }
    }

    /// <summary>
    /// Applies departure to every slot collected in <see cref="_ready"/>. Requires <see cref="CharacterTable.Next"/> to be live.
    /// </summary>
    void ApplyReady(World world)
    {
        foreach (int slot in _ready)
        {
            if (world.Characters.Cold(slot) is { Departed: false } cold) Leave(world, slot, cold);
        }

        _ready.Clear();
    }

    /// <summary>
    /// Indexes currently played seats by faction index once per pass and clears the squad-attendance cache.
    /// </summary>
    void BuildPlayedSeats(World world)
    {
        _attended.Clear();
        _playedSeatsByFaction.Clear();
        _seatPoolUsed = 0;

        foreach (var seat in world.Players.Seats)
        {
            if (!ClanMembership.IsPlayed(world, seat)) continue;

            int faction = seat.Faction.Index;
            if (!_playedSeatsByFaction.TryGetValue(faction, out var list))
            {
                if (_seatPoolUsed < _seatPool.Count)
                {
                    list = _seatPool[_seatPoolUsed++];
                    list.Clear();
                }
                else
                {
                    list = [];
                    _seatPool.Add(list);
                    _seatPoolUsed++;
                }

                _playedSeatsByFaction[faction] = list;
            }

            list.Add(seat);
        }
    }

    /// <summary>
    /// Lists the living human characters in the world whose squad no present player commands: their squads in <see cref="_unattended"/> and those
    /// that may leave (<see cref="MayLeave"/>) in <see cref="_waiting"/>.
    /// </summary>
    void FindWaiting(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var unattended = new HashSet<int>();
        _waiting.Clear();
        _waitingSet.Clear();
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (i >= prev.Length || !prev[i].Alive || table.Cold(i) is not { IsPlayer: true, DiedTick: < 0, Departed: false } cold
                || IsAttended(world, cold))
            {
                continue;
            }

            unattended.Add(cold.SquadId);
            if (MayLeave(cold))
            {
                _waiting.Add(i);
                _waitingSet.Add(i);
            }
        }

        Volatile.Write(ref _unattended, unattended);
    }

    /// <summary>
    /// <see cref="ClanMembership.Attended"/>, answered from <see cref="_playedSeatsByFaction"/> and cached once per look for each squad.
    /// </summary>
    bool IsAttended(World world, CharacterCold cold)
    {
        if (cold.SquadId < 0) return ComputeAttended(world, cold);
        if (_attended.TryGetValue(cold.SquadId, out bool known)) return known;

        return _attended[cold.SquadId] = ComputeAttended(world, cold);
    }

    /// <summary>
    /// Evaluates squad attendance against the pre-indexed played seats of <paramref name="cold"/>'s faction.
    /// </summary>
    bool ComputeAttended(World world, CharacterCold cold)
    {
        if (world.Players.OfCharacter(cold) is not { } faction) return true;
        if (!_playedSeatsByFaction.TryGetValue(faction.Index, out var seats)) return false;

        for (int i = 0; i < seats.Count; i++)
        {
            if (ClanMembership.Commands(world, seats[i], cold.SquadId)) return true;
        }

        return false;
    }

    /// <summary>
    /// Fills <see cref="_threatened"/>: the waiting characters an awake character of another faction fights (<see cref="CombatSystem.TargetOf"/>),
    /// or regards as an enemy while it aims its task at them or shares their place (<see cref="SightMap.SharePlace"/>) within
    /// <see cref="DangerRadius"/>. A character that itself has no present player threatens only whom it fights: two logged-off clans beside each
    /// other do not keep each other in the world; nor does a prisoner or carried character, which can neither move nor fight. An active fighter or
    /// hostile task target refreshes <see cref="CharacterCold.CombatEndedTick"/> so the combat logout timer runs after the threat breaks off.
    /// </summary>
    void FindThreatened(World world, PopulationData data, bool useGrid)
    {
        _threatened.Clear();
        if (_waiting.Count == 0) return;

        var table = world.Characters;
        var prev = table.Previous;
        var prevAlive = table.PreviousAlive;
        var posture = table.ColumnOf(ColdColumn.Posture);
        var combat = world.SystemOf<CombatSystem>();
        var memory = world.SystemOf<DialogueSystem>()?.Memory;
        for (int x = 0; x < prev.Length; x++)
        {
            if (prevAlive[x] == 0 || (posture[x] & (byte)PostureBits.Incapacitated) != 0) continue;
            if (table.Cold(x) is not { Medical: not { Incapacitated: true } } other) continue;

            int fights = combat?.TargetOf(x, prev[x].Generation).Slot ?? -1;
            int aims = other.Running is { Target.IsNone: false } running ? running.Target.Slot : -1;
            if (useGrid && (fights < 0 || !_waitingSet.Contains(fights)) && (aims < 0 || !_waitingSet.Contains(aims))) continue;

            bool harmless = other.IsImprisoned || !other.CarriedBy.IsNone || other.IsPlayer && Unattended(other);
            if (useGrid)
            {
                CheckDirectThreat(world, table, memory, data.Relations, x, other, harmless, fights, aims);
                continue;
            }

            foreach (int slot in _waiting)
            {
                var cold = table.Cold(slot)!;
                if (cold.Faction == other.Faction) continue;

                bool directFight = slot == fights;
                bool hostileAim = !harmless && slot == aims && CharacterFacts.RegardsEnemy(world, memory, data.Relations, x, other, slot, cold, true);
                if (directFight || hostileAim)
                {
                    cold.CombatEndedTick = world.Tick;
                    _threatened.Add(slot);
                    continue;
                }

                if (_threatened.Contains(slot)) continue;

                bool near = Vector3.DistanceSquared(prev[x].Position, prev[slot].Position) <= DangerRadius * DangerRadius;
                if (!harmless && near && world.Sight.SharePlace(x, slot)
                    && CharacterFacts.RegardsEnemy(world, memory, data.Relations, x, other, slot, cold, true))
                {
                    _threatened.Add(slot);
                }
            }
        }

        if (!useGrid) return;

        for (int i = 0; i < _waiting.Count; i++)
        {
            int slot = _waiting[i];
            if (_threatened.Contains(slot)) continue;

            var cold = table.Cold(slot)!;
            var pos = prev[slot].Position;
            var scan = new ThreatScan(this, world, table, memory, data.Relations, slot, cold, pos);
            world.Grid.QueryWithin(pos.X, pos.Z, DangerRadius, ref scan, VisitProximityThreat);
            if (scan.Threatened) _threatened.Add(slot);
        }
    }

    /// <summary>
    /// Checks whether <paramref name="other"/> at slot <paramref name="x"/> directly fights or aims a hostile task at a waiting character, refreshing
    /// its combat logout timer.
    /// </summary>
    void CheckDirectThreat(World world, CharacterTable table, SquadMemory? memory, Data.Gameplay.FactionRelations relations, int x,
        CharacterCold other, bool harmless, int fights, int aims)
    {
        if (fights >= 0 && _waitingSet.Contains(fights))
        {
            var cold = table.Cold(fights)!;
            if (cold.Faction != other.Faction)
            {
                cold.CombatEndedTick = world.Tick;
                _threatened.Add(fights);
            }
        }

        if (!harmless && aims >= 0 && aims != fights && _waitingSet.Contains(aims))
        {
            var cold = table.Cold(aims)!;
            if (cold.Faction != other.Faction && CharacterFacts.RegardsEnemy(world, memory, relations, x, other, aims, cold, true))
            {
                cold.CombatEndedTick = world.Tick;
                _threatened.Add(aims);
            }
        }
    }

    /// <summary>
    /// State for checking nearby hostile characters around one waiting slot via <see cref="SpatialGrid.QueryWithin"/>.
    /// </summary>
    struct ThreatScan(OfflineDepartures self, World world, CharacterTable table, SquadMemory? memory, Data.Gameplay.FactionRelations relations,
        int slot, CharacterCold cold, Vector3 pos)
    {
        /// <summary>
        /// Owning departure manager.
        /// </summary>
        public readonly OfflineDepartures Self = self;

        /// <summary>
        /// Simulation world.
        /// </summary>
        public readonly World World = world;

        /// <summary>
        /// Character table.
        /// </summary>
        public readonly CharacterTable Table = table;

        /// <summary>
        /// Dialogue memory for enemy checks.
        /// </summary>
        public readonly SquadMemory? Memory = memory;

        /// <summary>
        /// Faction relations for enemy checks.
        /// </summary>
        public readonly Data.Gameplay.FactionRelations Relations = relations;

        /// <summary>
        /// Waiting character slot.
        /// </summary>
        public readonly int Slot = slot;

        /// <summary>
        /// Waiting character record.
        /// </summary>
        public readonly CharacterCold Cold = cold;

        /// <summary>
        /// Waiting character position.
        /// </summary>
        public readonly Vector3 Pos = pos;

        /// <summary>
        /// Set true once any nearby hostile character threatens <see cref="Slot"/>.
        /// </summary>
        public bool Threatened;
    }

    /// <summary>
    /// Evaluates one nearby character from the spatial grid against a waiting slot in <see cref="FindThreatened"/>.
    /// </summary>
    static void VisitProximityThreat(int x, ref ThreatScan s)
    {
        if (s.Threatened || x == s.Slot) return;
        if (s.Table.PreviousAlive[x] == 0 || (s.Table.ColumnOf(ColdColumn.Posture)[x] & (byte)PostureBits.Incapacitated) != 0) return;
        if (s.Table.Cold(x) is not { Medical: not { Incapacitated: true } } other || other.Faction == s.Cold.Faction) return;
        if (other.IsImprisoned || !other.CarriedBy.IsNone || other.IsPlayer && s.Self.Unattended(other)) return;
        if (Vector3.DistanceSquared(s.Table.Previous[x].Position, s.Pos) > DangerRadius * DangerRadius) return;
        if (!s.World.Sight.SharePlace(x, s.Slot)) return;

        if (CharacterFacts.RegardsEnemy(s.World, s.Memory, s.Relations, x, other, s.Slot, s.Cold, true)) s.Threatened = true;
    }

    /// <summary>
    /// How many living characters out of the world each member brought into its faction (<see cref="CharacterCold.JoinedWith"/>).
    /// </summary>
    Dictionary<(int Faction, string Member), int> CountJoined(World world)
    {
        var table = world.Characters;
        var joined = new Dictionary<(int Faction, string Member), int>();
        foreach (var id in _gone)
        {
            if (!table.TryResolveKept(id, out int slot) || table.Cold(slot) is not { Departed: true, DiedTick: < 0 } cold) continue;
            if (cold.JoinedWith is not { } member) continue;

            var key = (cold.Faction, member);
            joined[key] = joined.GetValueOrDefault(key) + 1;
        }

        return joined;
    }

    /// <summary>
    /// Resolves a character during a tick (including suspended slots) or between ticks when a player rejoins.
    /// </summary>
    static CharacterCold? Kept(CharacterTable table, CharacterId id) =>
        table.TryResolveKept(id, out _) || table.IsAlive(id) ? table.Cold(id.Slot) : null;

    /// <summary>
    /// An NPC leaves on the player's shoulder. Register it first so the reverse return pass checks its carrier before the NPC.
    /// A carried player stays behind. A carrier unable to set that player down stays too.
    /// </summary>
    void Leave(World world, int slot, CharacterCold cold)
    {
        var table = world.Characters;
        if (!cold.Carrying.IsNone)
        {
            if (Kept(table, cold.Carrying) is { } body && CarrierOf(table, body) == cold)
                Depart(world, cold.Carrying, body);
            else if (world.SystemOf<CarrySystem>()?.LetGo(world, slot) != true) return;
        }

        var id = table.IdOf(slot);
        if (cold.InSomething == HeldState.Bed) world.Fixtures.LeaveBed(world, id);

        Depart(world, id, cold);
    }

    /// <summary>
    /// Removes the character from selections and marks it for suspension starting next tick.
    /// </summary>
    void Depart(World world, CharacterId id, CharacterCold cold)
    {
        cold.Departed = true;
        _gone.Add(id);
        foreach (var seat in world.Players.Seats) seat.Selection.Remove(id);
    }

    #endregion
}
