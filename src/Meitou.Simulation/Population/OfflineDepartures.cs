using System.Numerics;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// Takes the characters of players who are not there out of a server's world, and puts them back when one of them returns (docs/simulation.md
/// "Logging off", <b>Engine</b>). On server load (<see cref="DepartOnLoad"/>), every unattended living character that is not carried or imprisoned
/// leaves before tick 1 so offline players' squads are never exposed after a restart or crash. On disconnect (<see cref="DepartImmediate"/>) and on
/// the population's check (<see cref="Step"/>), an unattended character leaves immediately once it may: it is not carried, held in a cage or fighting,
/// its combat logout timer (<see cref="ServerScaling.LogoutSeconds"/>) has expired, nobody outside its faction fights it, and no awake character that
/// regards it as an enemy aims a task at it or stands within <see cref="DangerRadius"/> (for as long as
/// <see cref="ServerScaling.LogoutNearEnemySeconds"/> allows). One that left is <see cref="CharacterCold.Departed"/>:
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
    /// How many game seconds each of <see cref="_waiting"/> has been free to leave (<see cref="MayLeave"/>) without anybody fighting or aiming at it,
    /// summed from look to look, so a server that slows its ticks down counts right.
    /// </summary>
    Dictionary<CharacterId, double> _waited = [];

    /// <summary>
    /// <see cref="_waited"/> as of the look before, kept to be filled again.
    /// </summary>
    Dictionary<CharacterId, double> _waitedBefore = [];

    /// <summary>
    /// The tick of the last look.
    /// </summary>
    long _lookedTick;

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
                    if (Kept(table, carried) is { Departed: false }) dropped = true;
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
                bool livingPlayer = cold.IsPlayer && cold.DiedTick < 0;
                if (livingPlayer && !IsAttended(world, cold)) continue;
                if (CarrierOf(table, cold) is { Departed: true }) continue;

                if (livingPlayer && MayLeave(cold))
                    world.SystemOf<PlayerSystem>()?.Unstuck.CheckOnReturn(id, table.Previous[id.Slot].Position);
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
    /// The player character carrying this NPC or same-squad player character. Both handles must still resolve to each other. A player never leaves
    /// with a character from another faction or squad.
    /// </summary>
    internal static CharacterCold? CarrierOf(CharacterTable table, CharacterCold body)
    {
        if (body.CarriedBy.IsNone || Kept(table, body.CarriedBy) is not { IsPlayer: true } carrier) return null;
        if (body.IsPlayer && (body.SquadId < 0 || body.Faction != carrier.Faction || body.SquadId != carrier.SquadId)) return null;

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

        FindThreatened(world, data, server, useGrid);
        foreach (int slot in _waiting)
        {
            var cold = world.Characters.Cold(slot)!;
            if (!_threatened.Contains(slot) && !InCombatTimer(world, server, cold) && !CarriedInCombat(world, server, cold))
                _ready.Add(slot);
        }
    }

    /// <summary>
    /// Whether <paramref name="carrier"/> holds a living same-squad player character that is still in combat or its logout timer.
    /// </summary>
    static bool CarriedInCombat(World world, ServerScaling server, CharacterCold carrier)
    {
        if (carrier.Carrying.IsNone) return false;

        var table = world.Characters;
        if (Kept(table, carrier.Carrying) is not { IsPlayer: true, DiedTick: < 0 } body || CarrierOf(table, body) != carrier)
            return false;

        return body.InCombat || InCombatTimer(world, server, body);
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

        foreach (var seat in world.Players.Seats)
        {
            if (!ClanMembership.IsPlayed(world, seat)) continue;

            int faction = seat.Faction.Index;
            if (!_playedSeatsByFaction.TryGetValue(faction, out var list))
            {
                int next = _playedSeatsByFaction.Count;
                if (next == _seatPool.Count) _seatPool.Add([]);

                list = _seatPool[next];
                list.Clear();
                _playedSeatsByFaction.Add(faction, list);
            }

            list.Add(seat);
        }
    }

    /// <summary>
    /// Lists the living human characters in the world whose squad no present player commands: their squads in <see cref="_unattended"/> and those
    /// that may leave (<see cref="MayLeave"/>) in <see cref="_waiting"/>, with how long they have in <see cref="_waited"/>.
    /// </summary>
    void FindWaiting(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var unattended = new HashSet<int>();
        double passed = (world.Tick - _lookedTick) * world.TickSeconds;
        _lookedTick = world.Tick;
        (_waited, _waitedBefore) = (_waitedBefore, _waited);
        _waited.Clear();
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
                _waited[table.IdOf(i)] = _waitedBefore.TryGetValue(table.IdOf(i), out double waited) ? waited + passed : 0;
            }
        }

        Volatile.Write(ref _unattended, unattended);
    }

    /// <summary>
    /// <see cref="ClanMembership.Attended"/>, answered from <see cref="_playedSeatsByFaction"/> and cached once per look for each squad.
    /// </summary>
    bool IsAttended(World world, CharacterCold cold)
    {
        if (cold.SquadId >= 0 && _attended.TryGetValue(cold.SquadId, out bool known)) return known;

        bool attended = ClanMembership.Attended(world, cold, playedByFaction: _playedSeatsByFaction);
        if (cold.SquadId >= 0) _attended[cold.SquadId] = attended;

        return attended;
    }

    /// <summary>
    /// Fills <see cref="_threatened"/>: the waiting characters an awake character of another faction fights (<see cref="CombatSystem.TargetOf"/>),
    /// or regards as an enemy while it aims its task at them or shares their place (<see cref="SightMap.SharePlace"/>) within
    /// <see cref="DangerRadius"/>. A character that itself has no present player threatens only whom it fights: two logged-off clans beside each
    /// other do not keep each other in the world; nor does a prisoner or carried character, which can neither move nor fight, nor an enemy that has
    /// only stood near for longer than <see cref="ServerScaling.LogoutNearEnemySeconds"/> (<see cref="NearEnemyHolds"/>). An active fighter or
    /// hostile task target refreshes <see cref="CharacterCold.CombatEndedTick"/> so the combat logout timer runs after the threat breaks off.
    /// </summary>
    void FindThreatened(World world, PopulationData data, ServerScaling server, bool useGrid)
    {
        _threatened.Clear();

        var memory = world.SystemOf<DialogueSystem>()?.Memory;
        FindDirectThreats(world, memory, data.Relations, useGrid);

        var table = world.Characters;
        foreach (int slot in _waiting)
        {
            var cold = table.Cold(slot)!;
            if (_threatened.Contains(slot) || !NearEnemyHolds(server, table.IdOf(slot))) continue;

            var pos = table.Previous[slot].Position;
            var scan = new ThreatScan(this, world, memory, data.Relations, slot, cold, pos);
            if (useGrid) world.Grid.QueryWithinWhile(pos.X, pos.Z, DangerRadius, ref scan, CheckNearby);
            else CheckAll(ref scan);
        }
    }

    /// <summary>
    /// Whether an enemy that only stands near still keeps the waiting <paramref name="id"/> in the world: always without a limit
    /// (<see cref="ServerScaling.LogoutNearEnemySeconds"/> 0), else until it has <see cref="_waited"/> that long.
    /// </summary>
    bool NearEnemyHolds(ServerScaling server, CharacterId id) =>
        server.LogoutNearEnemySeconds <= 0 || _waited[id] < server.LogoutNearEnemySeconds;

    /// <summary>
    /// Fights and hostile aims refresh the timer even at a distance, so check both targets before any proximity search.
    /// </summary>
    void FindDirectThreats(World world, SquadMemory? memory, Data.Gameplay.FactionRelations relations, bool useGrid)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var prevAlive = table.PreviousAlive;
        var posture = table.ColumnOf(ColdColumn.Posture);
        var combat = world.SystemOf<CombatSystem>();

        for (int x = 0; x < prev.Length; x++)
        {
            // The column mirrors Previous only inside the tick. A disconnect can fall between ticks.
            if (useGrid ? prevAlive[x] == 0 : !prev[x].Alive) continue;
            if (Awake(table, x, posture) is not { } other) continue;

            int fights = combat?.TargetOf(x, prev[x].Generation).Slot ?? -1;
            if (fights >= 0 && _waitingSet.Contains(fights) && table.Cold(fights)!.Faction != other.Faction)
                Refresh(world, fights);

            // A finished task keeps its provenance, its target too: only the one it runs now aims at anyone.
            if (other.Running is not { Target.IsNone: false } running || !running.Runs((CharacterTask)prev[x].Task)) continue;

            int aims = running.Target.Slot;
            if (aims == fights || !_waitingSet.Contains(aims) || Harmless(other)) continue;

            var target = table.Cold(aims)!;
            if (target.Faction == other.Faction) continue;

            if (CharacterFacts.RegardsEnemy(world, memory, relations, x, other, aims, target, true)) Refresh(world, aims);
        }
    }

    /// <summary>
    /// Keeps the target in the world and starts its combat logout timer and its wait (<see cref="_waited"/>) afresh.
    /// </summary>
    void Refresh(World world, int slot)
    {
        world.Characters.Cold(slot)!.CombatEndedTick = world.Tick;
        _waited[world.Characters.IdOf(slot)] = 0;
        _threatened.Add(slot);
    }

    /// <summary>
    /// A living slot's character when awake, rejecting incapacitated slots before loading their records.
    /// </summary>
    static CharacterCold? Awake(CharacterTable table, int slot, ReadOnlySpan<byte> posture)
    {
        if ((posture[slot] & (byte)PostureBits.Incapacitated) != 0) return null;

        return table.Cold(slot) is { Medical: not { Incapacitated: true } } other ? other : null;
    }

    /// <summary>
    /// Characters that can keep only a direct combat target in the world.
    /// </summary>
    bool Harmless(CharacterCold other) => other.IsImprisoned || !other.CarriedBy.IsNone || other.IsPlayer && Unattended(other);

    /// <summary>
    /// The waiting character and the information needed to check its neighbours.
    /// </summary>
    readonly record struct ThreatScan(OfflineDepartures Self, World World, SquadMemory? Memory, Data.Gameplay.FactionRelations Relations,
        int Slot, CharacterCold Cold, Vector3 Pos);

    /// <summary>
    /// Between ticks there is no current grid. Visit living slots until the first nearby threat.
    /// </summary>
    static void CheckAll(ref ThreatScan scan)
    {
        int count = scan.World.Characters.HighWater;
        for (int x = 0; x < count; x++)
        {
            if (!CheckNearby(x, ref scan)) return;
        }
    }

    /// <summary>
    /// Checks one neighbour. Stop at the first nearby enemy, which blocks departure without refreshing the timer.
    /// </summary>
    static bool CheckNearby(int x, ref ThreatScan s)
    {
        if (x == s.Slot) return true;

        var table = s.World.Characters;
        ref readonly var row = ref table.Previous[x];
        if (!row.Alive || Vector3.DistanceSquared(row.Position, s.Pos) > DangerRadius * DangerRadius) return true;
        if (Awake(table, x, table.ColumnOf(ColdColumn.Posture)) is not { } other) return true;
        if (other.Faction == s.Cold.Faction || s.Self.Harmless(other)) return true;
        if (!s.World.Sight.SharePlace(x, s.Slot)) return true;
        if (!CharacterFacts.RegardsEnemy(s.World, s.Memory, s.Relations, x, other, s.Slot, s.Cold, true)) return true;

        s.Self._threatened.Add(s.Slot);
        return false;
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
    /// An NPC or same-squad player character leaves on the player's shoulder. Register it first so the reverse return pass checks its carrier
    /// before the carried character. A carried character from another faction or squad stays behind; a carrier unable to set it down stays too.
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
