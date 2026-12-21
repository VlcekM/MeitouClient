using System.Numerics;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Population;

/// <summary>
/// Takes the characters of players who are not there out of a server's world, and puts them back when one of them returns (docs/simulation.md
/// "Logging off", <b>Engine</b>). A living character of a human faction whose squad no present player commands
/// (<see cref="ClanMembership.Attended"/>) leaves once it may: it is not carried, held in a cage or fighting, nobody outside its faction fights it,
/// no awake character that regards it as an enemy aims a task at it or stands within <see cref="DangerRadius"/>, and its squad has been without a
/// player for <see cref="ServerScaling.LogoutSeconds"/> (no wait in a town or a base of its own faction). One that left is
/// <see cref="CharacterCold.Departed"/>: suspended every tick (<see cref="OfflineProtection"/>), so nothing reaches, targets or ages it, and left
/// out of what is published. One that may not leave stays in the world as it is, its hunger alone stopped (<see cref="Unattended"/>). Looked at in
/// the population's check; nothing of it is saved, so after a load everyone is in the world and leaves again by the same rules.
/// </summary>
sealed class OfflineDepartures
{
    /// <summary>
    /// How near an awake character that regards one as an enemy keeps it in the world: the outdoor sight range.
    /// </summary>
    public const float DangerRadius = AggroSystem.OutdoorSight;

    /// <summary>
    /// The tick each squad (by id; -1: the characters of no squad) was first seen without a present player.
    /// </summary>
    readonly Dictionary<int, long> _since = [];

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

    /// <summary>
    /// One look, in the population's check: the departed whose player is back return, then each character without one leaves when it may.
    /// </summary>
    public void Step(World world, PopulationData data, ServerScaling server)
    {
        Return(world);
        FindWaiting(world);
        if (_waiting.Count == 0) return;

        FindThreatened(world, data);
        foreach (int slot in _waiting)
        {
            var cold = world.Characters.Cold(slot)!;
            if (!_threatened.Contains(slot) && Waited(world, data, server, slot, cold)) Leave(world, slot, cold);
        }
    }

    /// <summary>
    /// Members missing from the picker who will nevertheless return with the player on leaving a clan.
    /// </summary>
    internal int JoinedCount(CharacterTable table, Player.PlayerSeat seat)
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
    /// Lists the living human characters in the world whose squad no present player commands: their squads in <see cref="_unattended"/>, timed in
    /// <see cref="_since"/>, and those that may leave (<see cref="MayLeave"/>) in <see cref="_waiting"/>.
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
            if (!prev[i].Alive || table.Cold(i) is not { IsPlayer: true, DiedTick: < 0 } cold || IsAttended(world, cold)) continue;

            unattended.Add(cold.SquadId);
            _since.TryAdd(cold.SquadId, world.Tick);
            if (MayLeave(cold)) _waiting.Add(i);
        }

        Forget(unattended);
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
    /// Whether the character's own state lets it leave: not carried, not held in a cage or a restraint, not in a fight.
    /// </summary>
    internal static bool MayLeave(CharacterCold cold) => cold.CarriedBy.IsNone && !cold.IsImprisoned && !cold.InCombat;

    /// <summary>
    /// Drops the times of the squads no longer in <paramref name="unattended"/>: a player commands them again, or they are gone.
    /// </summary>
    void Forget(HashSet<int> unattended)
    {
        List<int>? stale = null;
        foreach (int squad in _since.Keys)
        {
            if (!unattended.Contains(squad)) (stale ??= []).Add(squad);
        }

        if (stale is null) return;

        foreach (int squad in stale) _since.Remove(squad);
    }

    /// <summary>
    /// Fills <see cref="_threatened"/>: the waiting characters an awake character of another faction fights (<see cref="CombatSystem.TargetOf"/>),
    /// or regards as an enemy while it aims its task at them or stands within <see cref="DangerRadius"/>. A character that itself has no present
    /// player threatens only whom it fights: two logged-off clans beside each other do not keep each other in the world.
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
                if (cold.Faction == other.Faction || _threatened.Contains(slot)) continue;

                bool near = Vector3.DistanceSquared(prev[x].Position, prev[slot].Position) <= DangerRadius * DangerRadius;
                bool hostile = !away && (slot == aims || near) && CharacterFacts.RegardsEnemy(world, memory, data.Relations, x, other, slot, cold, true);
                if (slot == fights || hostile) _threatened.Add(slot);
            }
        }
    }

    /// <summary>
    /// Whether the squad of the character in <paramref name="slot"/> has been without a player long enough: at once in a town or a base of its own
    /// faction (<see cref="Sheltered"/>), else <see cref="ServerScaling.LogoutSeconds"/> of game time.
    /// </summary>
    bool Waited(World world, PopulationData data, ServerScaling server, int slot, CharacterCold cold)
    {
        float wait = Sheltered(world, data, cold.Faction, world.Characters.Previous[slot].Position) ? 0 : server.LogoutSeconds;

        return (world.Tick - _since[cold.SquadId]) * world.TickSeconds >= wait;
    }

    /// <summary>
    /// Whether <paramref name="at"/> is inside a placed town's radius (<see cref="PopulationData.TownAt"/>) or that of an outpost
    /// <paramref name="faction"/> owns.
    /// </summary>
    static bool Sheltered(World world, PopulationData data, int faction, Vector3 at)
    {
        if (data.TownAt(at) >= 0) return true;

        var flat = new Vector2(at.X, at.Z);
        foreach (var town in world.Buildings.Towns)
        {
            if (town.Owner != faction) continue;
            if (Vector2.DistanceSquared(flat, new(town.Position.X, town.Position.Z)) <= town.Radius * town.Radius) return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves a character during a tick (including suspended slots) or between ticks when a player rejoins.
    /// </summary>
    static CharacterCold? Kept(CharacterTable table, CharacterId id) =>
        table.TryResolveKept(id, out _) || table.IsAlive(id) ? table.Cold(id.Slot) : null;

    /// <summary>
    /// The player character carrying this NPC. Both handles must still resolve to each other. A player never leaves with another player.
    /// </summary>
    internal static CharacterCold? CarrierOf(CharacterTable table, CharacterCold body)
    {
        if (body.IsPlayer || body.CarriedBy.IsNone || Kept(table, body.CarriedBy) is not { IsPlayer: true } carrier) return null;

        return Kept(table, carrier.Carrying) == body ? carrier : null;
    }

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
}
