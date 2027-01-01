using System.Numerics;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Bots;

/// <summary>
/// A benchmark patrol. Let the server pursue a picked enemy and report when it falls. After combat the squad tends its wounded
/// and tries to loot the downed enemy once. Decisions use only the bot's current replica and retain no snapshot references.
/// </summary>
internal sealed class BotCombat
{
    /// <summary>
    /// Patrol search distance in world units. The attack order itself follows a moving opponent.
    /// </summary>
    const float PatrolRadius = 900;

    /// <summary>
    /// Keep a patrol local to the lead rather than pulling distant squad members across the map.
    /// </summary>
    const float SquadRadius = 400;

    /// <summary>
    /// The last opponent this bot ordered an attack on, including its generation to reject a reused slot.
    /// </summary>
    CharacterId _opponent = CharacterId.None;

    /// <summary>
    /// Decisions before retrying an order on a patient when a kit may be missing.
    /// </summary>
    int _aidDelay;

    /// <summary>
    /// A stalled replica must not repeat commands for the same frame.
    /// </summary>
    long _sentAt = -1;

    /// <summary>
    /// Whether a fallback movement order would interrupt an ongoing action or has no available recipient.
    /// </summary>
    internal bool Busy { get; private set; }

    /// <summary>
    /// Kind of the last command sent, for aggregate activity counts. A send does not imply the order succeeded in the world.
    /// </summary>
    internal string LastAction { get; private set; } = "";

    /// <summary>
    /// One decision. Return false with <see cref="Busy"/> clear when the squad can resume patrolling.
    /// </summary>
    internal bool Warrior(WorldSnapshot snapshot, IReadOnlyList<CharacterSnapshot> mine, ReplicaLink link, Random random)
    {
        Busy = true;
        if (_sentAt == snapshot.Tick) return false;

        CharacterSnapshot? lead = null;
        foreach (var member in mine)
        {
            if (!Ready(member)) continue;
            lead ??= member;

            if (Nearby(lead, member) && member.Task is CharacterTask.Attack or CharacterTask.Treat or CharacterTask.Loot)
                return false;
        }

        if (lead is null) return false;

        var (threat, enemy, body) = LookAround(snapshot, lead);
        if (threat is not null) return Fight(snapshot.Tick, link, mine, lead, threat);

        var helper = Helper(mine, lead, random);
        if (_aidDelay > 0) _aidDelay--;
        else if (helper is not null && Patient(mine, lead) is { } patient)
            return Treat(snapshot.Tick, link, helper, patient, random);

        if (body is not null && helper is not null)
        {
            if (!Send(link, new LootOrder([helper.Id], body.Id) { Tick = snapshot.Tick }, "loot")) return false;

            _opponent = CharacterId.None;
            return true;
        }

        if (enemy is not null) return Fight(snapshot.Tick, link, mine, lead, enemy);

        Busy = false;
        return false;
    }

    /// <summary>
    /// Current attackers take precedence. Ignore human factions, sleeping characters, prisoners and bodies other than the patrol's own quarry.
    /// </summary>
    (CharacterSnapshot? Threat, CharacterSnapshot? Enemy, CharacterSnapshot? Body) LookAround(WorldSnapshot snapshot, CharacterSnapshot lead)
    {
        CharacterSnapshot? threat = null;
        CharacterSnapshot? enemy = null;
        CharacterSnapshot? body = null;
        float danger = PatrolRadius * PatrolRadius;
        float nearest = danger;

        foreach (var c in snapshot.Characters)
        {
            if (c.Dormant || c.IsPlayer || c.Imprisoned || !c.CarriedBy.IsNone || c.Asleep) continue;

            float distance = Vector3.DistanceSquared(lead.Position, c.Position);
            if (distance > PatrolRadius * PatrolRadius) continue;

            if (c.Down)
            {
                if (c.Id == _opponent && c.NoLootGuilt && c.CanOpenInventory) body = c;
                continue;
            }

            if (!c.Standing || !c.HostileToPlayer) continue;
            if (c.FightsPlayer && distance < danger)
            {
                threat = c;
                danger = distance;
            }
            else if (distance < nearest)
            {
                enemy = c;
                nearest = distance;
            }
        }

        return (threat, enemy, body);
    }

    /// <summary>
    /// Order nearby members of the same squad, never an empty selection (which would fall back to the server's previous selection).
    /// </summary>
    bool Fight(long tick, ReplicaLink link, IReadOnlyList<CharacterSnapshot> mine, CharacterSnapshot lead, CharacterSnapshot target)
    {
        var fighters = new List<CharacterId>();
        foreach (var member in mine)
        {
            if (Ready(member) && Nearby(lead, member)) fighters.Add(member.Id);
            if (fighters.Count == 8) break;
        }

        var order = new AttackOrder(fighters, target.Id) { Tick = tick, Picked = true, Defensive = target.FightsPlayer };
        if (!Send(link, order, "attack")) return false;

        _opponent = target.Id;
        return true;
    }

    /// <summary>
    /// Prioritize an unconscious squadmate. Living characters may also need repair or a splint.
    /// </summary>
    static CharacterSnapshot? Patient(IReadOnlyList<CharacterSnapshot> mine, CharacterSnapshot lead)
    {
        CharacterSnapshot? hurt = null;
        foreach (var c in mine)
        {
            if (c.Dormant || c.Body is not { Dead: false } body || !Nearby(lead, c)) continue;
            if (!body.NeedsAid && !body.NeedsSplint) continue;
            if (body.Unconscious) return c;

            hurt ??= c;
        }

        return hurt;
    }

    /// <summary>
    /// Vary who tries to use a kit, since the inventories of off-screen or unselected characters may be unknown.
    /// </summary>
    static CharacterSnapshot? Helper(IReadOnlyList<CharacterSnapshot> mine, CharacterSnapshot lead, Random random)
    {
        int start = random.Next(mine.Count);
        for (int i = 0; i < mine.Count; i++)
        {
            var c = mine[(start + i) % mine.Count];
            if (Ready(c) && !c.Animal && !c.InCombat && Nearby(lead, c)) return c;
        }

        return null;
    }

    /// <summary>
    /// The same orders as the first aid, repair and splint menu verbs. The server verifies kit availability and reach.
    /// </summary>
    bool Treat(long tick, ReplicaLink link, CharacterSnapshot medic, CharacterSnapshot patient, Random random)
    {
        var body = patient.Body!.Value;
        bool sent;
        if (body.NeedsAid)
        {
            var order = new TreatOrder([medic.Id], patient.Id) { Tick = tick, Robot = body.NeedsRobotAid };
            sent = Send(link, order, body.NeedsRobotAid ? "repair" : "aid");
        }
        else sent = Send(link, new SplintOrder([medic.Id], patient.Id) { Tick = tick }, "splint");

        if (sent) _aidDelay = random.Next(2, 5);
        return sent;
    }

    /// <summary>
    /// Whether the patrol can issue a fresh order to this character.
    /// </summary>
    static bool Ready(CharacterSnapshot c) => !c.Dormant && c.Conscious && !c.Down && !c.Imprisoned && !c.Asleep;

    /// <summary>
    /// Whether the character is with the patrol.
    /// </summary>
    static bool Nearby(CharacterSnapshot lead, CharacterSnapshot c) =>
        lead.SquadId == c.SquadId && Vector3.DistanceSquared(lead.Position, c.Position) <= SquadRadius * SquadRadius;

    /// <summary>
    /// Only update the action label and tick after the command reaches the transport.
    /// </summary>
    bool Send(ReplicaLink link, SimCommand command, string action)
    {
        if (!link.SendCommand(command)) return false;

        LastAction = action;
        _sentAt = command.Tick;
        Busy = false;
        return true;
    }
}
