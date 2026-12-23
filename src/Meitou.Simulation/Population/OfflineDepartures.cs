using System.Numerics;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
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
    /// How near an awake character that regards one as an enemy keeps it in the world: the outdoor sight range.
    /// </summary>
    public const float DangerRadius = AggroSystem.OutdoorSight;

    /// <summary>
    /// The characters out of the world.
    /// </summary>
    readonly List<CharacterId> _gone = [];

    /// <summary>
    /// The slots of the characters that would leave at this look if nothing threatens them.
    /// </summary>
    readonly List<int> _waiting = [];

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
    /// The ids of the squads without a present player as of the last look; replaced whole, so any thread reads it.
    /// </summary>
    HashSet<int> _unattended = [];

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
        _attended.Clear();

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
        Return(world);
        CollectReady(world, data, server);
        ApplyReady(world);
    }

    /// <summary>
    /// Immediately departs unattended characters that may leave right now (between ticks, e.g. on client disconnect). Returns true when any
    /// character departed (the caller's operator step republishes the snapshot).
    /// </summary>
    internal bool DepartImmediate(World world, PopulationData data, ServerScaling server)
    {
        CollectReady(world, data, server);
        if (_ready.Count == 0) return false;

        world.RunOperatorStep(() => ApplyReady(world));
        return true;
    }

    /// <summary>
    /// Members missing from the picker who will nevertheless return with the player on leaving a clan.
    /// </summary>
    internal int JoinedCount(CharacterTable table, PlayerSeat seat)
    {
        int count = 0;
        foreach (var id in _gone)
        {
            if (!table.TryResolveKept(id, out int slot) || table.Cold(slot) is not { Departed: true, DiedTick: < 0 } cold) continue;
            if (cold.Faction == seat.Faction.Index && cold.JoinedWith == seat.MemberKey) count++;
        }

        return count;
    }

    /// <summary>
    /// Puts back each departed character a present player commands again, and forgets the ones that are gone from the table or dead; returns true
    /// when any character returned.
    /// </summary>
    internal bool Return(World world)
    {
        bool returned = false;
        var table = world.Characters;
        for (int g = _gone.Count - 1; g >= 0; g--)
        {
            var id = _gone[g];
            var cold = Kept(table, id);
            if (cold is { Departed: true })
            {
                if (cold.IsPlayer && cold.DiedTick < 0 && !ClanMembership.Attended(world, cold)) continue;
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
    /// Whether any living, non-departed character of <paramref name="seat"/>'s faction would stay in the world if <paramref name="seat"/>
    /// disconnected right now: disconnecting would leave its squad unattended, and the character is in combat, on the combat logout timer,
    /// threatened by an enemy, carried or imprisoned. Thread-safe for concurrent seat capture.
    /// </summary>
    internal bool WillStayOnLeave(World world, PopulationData data, ServerScaling server, PlayerSeat seat)
    {
        if (!seat.Faction.Exists || seat.Id <= 0 || seat.Away) return false;

        var table = world.Characters;
        var prev = table.Previous;
        var aggro = world.SystemOf<AggroSystem>();
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (!prev[slot].Alive || table.Cold(slot) is not { IsPlayer: true, DiedTick: < 0, Departed: false } cold) continue;
            if (!seat.Faction.Includes(cold)) continue;
            if (!ClanMembership.Commands(world, seat, cold.SquadId)) continue;
            if (ClanMembership.Attended(world, cold, excluding: seat)) continue;

            if (!MayLeave(cold) || InCombatTimer(world, server, cold)) return true;
            if (aggro?.SensesOf(slot) is { ThreatToMe: > 0 } or { Enemies: > 0, NearestEnemy: <= DangerRadius }) return true;
            if (cold.Medical is { Incapacitated: true } && HasNearbyEnemy(world, data, slot, cold)) return true;
        }

        return false;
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
    void CollectReady(World world, PopulationData data, ServerScaling server)
    {
        _ready.Clear();
        FindWaiting(world);
        if (_waiting.Count == 0) return;

        FindThreatened(world, data);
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
    /// Lists the living human characters in the world whose squad no present player commands: their squads in <see cref="_unattended"/> and those
    /// that may leave (<see cref="MayLeave"/>) in <see cref="_waiting"/>.
    /// </summary>
    void FindWaiting(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var unattended = new HashSet<int>();
        _waiting.Clear();
        _attended.Clear();
        for (int i = 0; i < prev.Length; i++)
        {
            if (!prev[i].Alive || table.Cold(i) is not { IsPlayer: true, DiedTick: < 0, Departed: false } cold || IsAttended(world, cold)) continue;

            unattended.Add(cold.SquadId);
            if (MayLeave(cold)) _waiting.Add(i);
        }

        Volatile.Write(ref _unattended, unattended);
    }

    /// <summary>
    /// <see cref="ClanMembership.Attended"/>, asked once a look for each squad.
    /// </summary>
    bool IsAttended(World world, CharacterCold cold)
    {
        if (cold.SquadId < 0) return ClanMembership.Attended(world, cold);
        if (_attended.TryGetValue(cold.SquadId, out bool known)) return known;

        return _attended[cold.SquadId] = ClanMembership.Attended(world, cold);
    }

    /// <summary>
    /// Fills <see cref="_threatened"/>: the waiting characters an awake character of another faction fights (<see cref="CombatSystem.TargetOf"/>),
    /// or regards as an enemy while it aims its task at them or stands within <see cref="DangerRadius"/>. A character that itself has no present
    /// player threatens only whom it fights: two logged-off clans beside each other do not keep each other in the world. An active fighter or hostile
    /// task target refreshes <see cref="CharacterCold.CombatEndedTick"/> so the combat logout timer runs after the threat breaks off.
    /// </summary>
    void FindThreatened(World world, PopulationData data)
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
            bool away = other.IsPlayer && Unattended(other);
            foreach (int slot in _waiting)
            {
                var cold = table.Cold(slot)!;
                if (cold.Faction == other.Faction) continue;

                bool directFight = slot == fights;
                bool hostileAim = !away && slot == aims && CharacterFacts.RegardsEnemy(world, memory, data.Relations, x, other, slot, cold, true);
                if (directFight || hostileAim)
                {
                    cold.CombatEndedTick = world.Tick;
                    _threatened.Add(slot);
                    continue;
                }

                if (_threatened.Contains(slot)) continue;

                bool near = Vector3.DistanceSquared(prev[x].Position, prev[slot].Position) <= DangerRadius * DangerRadius;
                if (!away && near && CharacterFacts.RegardsEnemy(world, memory, data.Relations, x, other, slot, cold, true))
                    _threatened.Add(slot);
            }
        }
    }

    /// <summary>
    /// Spatial-grid enemy check for an incapacitated character whose own senses have faded: true when any awake enemy stands within
    /// <see cref="DangerRadius"/> or fights it.
    /// </summary>
    bool HasNearbyEnemy(World world, PopulationData data, int slot, CharacterCold cold)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var pos = prev[slot].Position;
        var state = new NearbyEnemyState(this, world, data, slot, cold, world.SystemOf<CombatSystem>(), world.SystemOf<DialogueSystem>()?.Memory);
        world.Grid.QueryWithin(pos.X, pos.Z, DangerRadius, ref state, CheckNearbyEnemy);
        return state.Found;
    }

    /// <summary>
    /// Visitor callback for <see cref="HasNearbyEnemy"/>.
    /// </summary>
    static void CheckNearbyEnemy(int otherSlot, ref NearbyEnemyState state)
    {
        if (state.Found || otherSlot == state.Slot) return;

        var table = state.World.Characters;
        var prev = table.Previous;
        if (!prev[otherSlot].Alive || table.Cold(otherSlot) is not { Medical: not { Incapacitated: true } } other) return;
        if (other.Faction == state.Cold.Faction) return;

        int fights = state.Combat?.TargetOf(otherSlot, prev[otherSlot].Generation).Slot ?? -1;
        if (fights == state.Slot)
        {
            state.Found = true;
            return;
        }

        if (other.IsPlayer && state.Departures.Unattended(other)) return;
        if (CharacterFacts.RegardsEnemy(state.World, state.Memory, state.Data.Relations, otherSlot, other, state.Slot, state.Cold, true))
            state.Found = true;
    }

    /// <summary>
    /// Stack state for <see cref="CheckNearbyEnemy"/>.
    /// </summary>
    struct NearbyEnemyState(OfflineDepartures departures, World world, PopulationData data, int slot, CharacterCold cold, CombatSystem? combat,
        SquadMemory? memory)
    {
        /// <summary>
        /// Owning departures tracker for unattended checks.
        /// </summary>
        public readonly OfflineDepartures Departures = departures;

        /// <summary>
        /// World being queried.
        /// </summary>
        public readonly World World = world;

        /// <summary>
        /// Population data providing faction relations.
        /// </summary>
        public readonly PopulationData Data = data;

        /// <summary>
        /// Target character slot.
        /// </summary>
        public readonly int Slot = slot;

        /// <summary>
        /// Target character cold data.
        /// </summary>
        public readonly CharacterCold Cold = cold;

        /// <summary>
        /// Combat system for active fight target lookup.
        /// </summary>
        public readonly CombatSystem? Combat = combat;

        /// <summary>
        /// Squad memory for enemy checks.
        /// </summary>
        public readonly SquadMemory? Memory = memory;

        /// <summary>
        /// Whether any threatening enemy was found.
        /// </summary>
        public bool Found;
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
