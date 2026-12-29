using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Party = Meitou.Game.Host.CombatData.Party;

namespace Meitou.Game.Host;

/// <summary>
/// One world's share of <see cref="CombatData"/>: fights between players' characters of different clans, players' characters knocked out, up again
/// and dead, and goods taken from another clan. It only reads the world and has no state the simulation or the save sees.
/// </summary>
sealed class CombatRecorder(CombatData data) : ICombatHitObserver, IKnockoutObserver, ICharacterDeathObserver, IGoodsTakenObserver
{
    /// <summary>
    /// Game seconds without a landed blow between two characters that end their fight, and that a blow still explains a knockout for.
    /// </summary>
    const double QuietSeconds = 30;

    /// <summary>
    /// How near a clan mate counts as in the group: 100 m.
    /// </summary>
    const float GroupRadius = 1000;

    /// <summary>
    /// The last blow a player's character took.
    /// </summary>
    readonly record struct Blow(Party Attacker, long Tick);

    /// <summary>
    /// A fight between two characters: who landed the first blow on whom, and the last blow either landed.
    /// </summary>
    readonly record struct Fight(Party Attacker, Party Victim, long LastTick, double LastSeconds, Vector3 LastPosition);

    /// <summary>
    /// This world's players' characters by number.
    /// </summary>
    readonly Dictionary<CharacterId, int> _people = [];

    /// <summary>
    /// The last blow each player's character took.
    /// </summary>
    readonly Dictionary<CharacterId, Blow> _blows = [];

    /// <summary>
    /// Who knocked out each player's character that is down, for a death that names no killer (bleeding out).
    /// </summary>
    readonly Dictionary<CharacterId, Party> _downedBy = [];

    /// <summary>
    /// The fights going on, by the two character numbers, the lower first.
    /// </summary>
    readonly Dictionary<(int, int), Fight> _fights = [];

    #region Observed events

    /// <inheritdoc/>
    public void HitResolved(World world, in CombatHit hit)
    {
        var victim = PartyOf(world, hit.Victim);
        if (!victim.IsPlayer) return;

        var attacker = PartyOf(world, hit.Attacker);
        _blows[hit.Victim] = new Blow(attacker, world.Tick);
        if (!attacker.IsPlayer || attacker.Clan == victim.Clan) return;

        var pair = (Math.Min(attacker.Person, victim.Person), Math.Max(attacker.Person, victim.Person));
        double now = data.Seconds;
        if (_fights.TryGetValue(pair, out var fight))
        {
            _fights[pair] = fight with { LastTick = world.Tick, LastSeconds = now, LastPosition = hit.VictimPosition };
            return;
        }

        _fights[pair] = new Fight(attacker, victim, world.Tick, now, hit.VictimPosition);
        WriteCounted(world, "fight_start", attacker, victim, hit.VictimPosition);
    }

    /// <inheritdoc/>
    public void KnockoutChanged(World world, in KnockoutChange change)
    {
        var victim = PartyOf(world, change.Character);
        if (!victim.IsPlayer || !world.Characters.TryResolveNext(change.Character, out int slot)) return;
        if (world.Characters.Cold(slot)?.Medical is not { Dead: false }) return;

        var position = world.Characters.Next[slot].Position;
        if (!change.Unconscious)
        {
            _downedBy.Remove(change.Character);
            data.Write(new CombatData.Row(data.Seconds, "up", Party.Nobody, victim, position));
            return;
        }

        var attacker = LastAttacker(world, change.Character);
        _downedBy[change.Character] = attacker;
        WriteCounted(world, "knockout", attacker, victim, position);
    }

    /// <inheritdoc/>
    public void Died(World world, in CharacterDeath death)
    {
        var victim = PartyOf(world, death.Victim);
        if (!victim.IsPlayer || !world.Characters.TryResolveNext(death.Victim, out int slot)) return;

        var attacker = PartyOf(world, death.Killer);
        if (attacker == Party.Nobody) attacker = LastAttacker(world, death.Victim);
        if (attacker == Party.Nobody) attacker = _downedBy.GetValueOrDefault(death.Victim, Party.Nobody);

        WriteCounted(world, "death", attacker, victim, world.Characters.Next[slot].Position);
        _downedBy.Remove(death.Victim);
        _blows.Remove(death.Victim);
    }

    /// <inheritdoc/>
    public void GoodsTaken(World world, in GoodsTaken take)
    {
        if (take.Caught || world.Players.Of(take.OwnerFaction) is null) return;

        var taker = PartyOf(world, take.Taker);
        int ownerClan = data.Clan(take.OwnerFaction);
        if (!taker.IsPlayer || taker.Clan == ownerClan || !world.Characters.TryResolveNext(take.Taker, out int slot)) return;

        var owner = PartyOf(world, take.Owner);
        if (owner == Party.Nobody) owner = new Party(-1, ownerClan);   // out of a container or machine

        data.Write(new CombatData.Row(data.Seconds, "goods_taken", taker, owner, world.Characters.Next[slot].Position,
            Item: take.Record, Units: take.Units));
    }

    #endregion

    #region Fights ending

    /// <summary>
    /// Once a second ends the fights that went quiet and forgets the blows too old to explain anything.
    /// </summary>
    public void SlowWorld(World world)
    {
        if (world.Tick % (long)Math.Round(1 / world.TickSeconds) != 0) return;

        foreach (var (pair, fight) in _fights)
        {
            if (!Quiet(world, fight.LastTick)) continue;

            data.Write(new CombatData.Row(fight.LastSeconds, "fight_end", fight.Attacker, fight.Victim, fight.LastPosition));
            _fights.Remove(pair);
        }

        foreach (var (character, blow) in _blows)
        {
            if (Quiet(world, blow.Tick)) _blows.Remove(character);
        }
    }

    /// <summary>
    /// Whether <see cref="QuietSeconds"/> of the world's time passed since <paramref name="tick"/>.
    /// </summary>
    static bool Quiet(World world, long tick) => (world.Tick - tick) * world.TickSeconds > QuietSeconds;

    #endregion

    #region Who and how many

    /// <summary>
    /// The numbers of <paramref name="id"/>; nobody for none or a character gone from the world (a bolt's shooter).
    /// </summary>
    Party PartyOf(World world, CharacterId id)
    {
        if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) return Party.Nobody;
        if (!cold.IsPlayer) return Party.Npc;

        if (!_people.TryGetValue(id, out int person)) _people[id] = person = data.NewPerson();
        return new Party(person, data.Clan(cold.Faction));
    }

    /// <summary>
    /// Who landed the last blow on <paramref name="victim"/>, when it was recent.
    /// </summary>
    Party LastAttacker(World world, CharacterId victim) =>
        _blows.TryGetValue(victim, out var blow) && !Quiet(world, blow.Tick) ? blow.Attacker : Party.Nobody;

    /// <summary>
    /// Writes a row with both sides' groups counted around the place.
    /// </summary>
    void WriteCounted(World world, string name, Party attacker, Party victim, Vector3 position)
    {
        var (attackers, victims) = Groups(world, attacker, victim, position);
        data.Write(new CombatData.Row(data.Seconds, name, attacker, victim, position, attackers, victims));
    }

    /// <summary>
    /// The conscious characters of each side's clan within <see cref="GroupRadius"/> of the place, the fighters themselves among them; -1 for a side
    /// that is no player's.
    /// </summary>
    (int Attackers, int Victims) Groups(World world, Party attacker, Party victim, Vector3 position)
    {
        int attackers = 0, victims = 0;
        var table = world.Characters;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            ref readonly var hot = ref table.Next[slot];
            if (!hot.Alive || Vector3.DistanceSquared(hot.Position, position) > GroupRadius * GroupRadius) continue;
            if (table.Cold(slot) is not { Medical: { Dead: false, Unconscious: false } } cold) continue;

            int clan = data.Clan(cold.Faction);
            if (clan == attacker.Clan) attackers++;
            if (clan == victim.Clan) victims++;
        }

        return (attacker.IsPlayer ? attackers : -1, victims);
    }

    #endregion
}
