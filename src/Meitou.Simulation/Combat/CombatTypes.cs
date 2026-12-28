using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Combat;

/// <summary>
/// Orders the characters to fight <see cref="Target"/> (the AI's "attack" task, a player's attack command): they draw their weapon, close in and
/// attack until one of them is down.
/// </summary>
public sealed record AttackOrder(IReadOnlyList<CharacterId> Attackers, CharacterId Target) : OrderCommand
{
    /// <summary>
    /// The individual attack at the end of a shared Attack Move. It continues the move's selection.
    /// </summary>
    internal bool FromAttackMove { get; init; }

    /// <summary>
    /// A fight the attackers did not pick: an answer to being attacked (<see cref="RetaliationSystem"/>). The player's defence does not count as an
    /// assault on the other faction.
    /// </summary>
    public bool Defensive { get; init; }

    /// <summary>
    /// The player picked this target (a right click, Attack Target, Attack Unprovoked): the attackers keep it rather than turning on one that lost
    /// the initiative roll to them.
    /// </summary>
    public bool Picked { get; init; }

    /// <summary>
    /// The player's Attack Unprovoked (row 61): the only attack that books an Assault and marks the attacker ordered (<c>Task_FocusedMeleeAttack</c>
    /// flag, <b>Verified</b>); Attack Target (5) and the AI's fights do neither. Needs <see cref="Picked"/>.
    /// </summary>
    public bool Unprovoked { get; init; }

    /// <summary>
    /// The player's Attack All (row 16 "Attacking enemies"): an order in each attacker's queue that fights the enemy its finder takes, one after
    /// the other until it takes none. <see cref="Target"/> is the clicked enemy, which nobody has to fight.
    /// </summary>
    public bool All { get; init; }

    /// <summary>
    /// An order in a queue whose finder picked <see cref="Target"/> (16, 101, 248): the fight starts with the fighter itself in deep water too
    /// (<see cref="CombatSystem.CanEngage"/>).
    /// </summary>
    internal bool Finder { get; init; }

    /// <summary>
    /// The attackers' own fight on this target ended without a target choice and their goal asks it again (<c>AiSystem.SendFights</c>): the fight
    /// going on, so its start is no event.
    /// </summary>
    public bool Resumes { get; init; }

    /// <summary>
    /// The chooser's source the fight stands in for (<see cref="TaskStart.Start"/>); null: an order when <see cref="Picked"/>, a reaction when
    /// <see cref="Defensive"/>, else a goal.
    /// </summary>
    public TaskSource? Source { get; init; }

    /// <summary>
    /// The row the fight runs (<see cref="TaskRequest.Row"/>; null: told from <see cref="Picked"/> and <see cref="Defensive"/>): an engine order's own
    /// attack row, 4 Attacking.
    /// </summary>
    public TaskType? Row { get; init; }

    /// <summary>
    /// The job of the attackers' lists the fight runs (<see cref="TaskRequest.Job"/>; -1: none).
    /// </summary>
    public int Job { get; init; } = -1;

    /// <summary>
    /// Why the fight starts, for the event log (<see cref="EventLog.Fight"/>: "a crime alarm"); null: told from the row and source.
    /// </summary>
    public string? Cause { get; init; }
}

/// <summary>
/// Shoot At (order 235, offered to a character on a turret): each character listed (the selection when empty) gets order 235 on <see cref="Target"/>
/// through its queue (<see cref="ShootAt"/>); a gunner's turret takes the target while it scores for it and is no friend, and waits while it is out of
/// range; otherwise it chooses itself.
/// </summary>
public sealed record ShootAtOrder(IReadOnlyList<CharacterId> Gunners, CharacterId Target) : OrderCommand;

/// <summary>
/// What a resolved blow did, for the log (a combat log, damage numbers, tests).
/// </summary>
public readonly record struct CombatLogEntry(
    long Tick,
    int Attacker,
    int Defender,
    int Blow,
    BlowOutcome Outcome,
    int Part,
    float Cut,
    float Blunt,
    float Pierce,
    float Stun,
    bool Knockout,
    bool Death)
{
    /// <summary>
    /// A crossbow bolt (blow 0), and whether it hit the character it was shot at (false: a friend or another enemy in the way).
    /// </summary>
    public bool Ranged { get; init; }

    /// <summary>
    /// Whether the bolt hit the character it was shot at (false: a friend or another enemy in the way).
    /// </summary>
    public bool Intended { get; init; }
}

/// <summary>
/// Settings of the <see cref="CombatSystem"/> that are the host's choice rather than the game's.
/// </summary>
public sealed record CombatOptions
{
    /// <summary>
    /// The system closes the distance to the target itself, in a straight line (no navmesh). Off when a movement system does it.
    /// </summary>
    public bool SelfApproach { get; init; } = true;

    /// <summary>
    /// The system runs the medical tick (bleeding, healing, waking) of the characters that have a body. Off when a needs system does it.
    /// </summary>
    public bool TickMedical { get; init; } = true;

    /// <summary>
    /// Keep a <see cref="CombatSystem.Log"/> of every resolved blow.
    /// </summary>
    public bool RecordLog { get; init; }

    /// <summary>
    /// The speed (units per second) a character closes in at when it has no speed stat set.
    /// </summary>
    public float ApproachSpeed { get; init; } = 30;

    /// <summary>
    /// How many enemies may melee one target at once (before the race's extra slots); null: CONSTANTS <c>max num attack slots</c> (1).
    /// </summary>
    public int? AttackSlots { get; init; }

    /// <summary>
    /// Kept for compiled mods. Defences always start on the tick they are chosen.
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public bool LateDefences
    {
        get => false;
        init { }
    }

    /// <summary>
    /// A turret's gunner faces along the barrel as the gun turns (Meitou fix); false: the game's facing, toward the turret.
    /// </summary>
    public bool GunnerFacesBarrel { get; init; }

    /// <summary>
    /// A fist attack with a small negative attack distance ("ma badpunch") reads it as positive (Meitou fix); false: as written, as the game does.
    /// </summary>
    public bool PunchReachFix { get; init; }

    /// <summary>
    /// A player gunner's turret harpoon that hits its intended victim books an Assault (Meitou fix); false: no crime, as the game does.
    /// </summary>
    public bool TurretAssault { get; init; }

    /// <summary>
    /// A turret or crossbowman neither chooses nor shoots a target inside another building (or on another floor of its own) that its senses do not
    /// see now (Meitou fix: such buildings' wall collision often stops below chest height); false: it shoots on the line of fire alone, as the game
    /// does.
    /// </summary>
    public bool IndoorTargetsNeedSight { get; init; }

    /// <summary>
    /// A gate's leaf that is not open stops the lines of fire, the closing ray and bolts (Meitou option; <see cref="GateLeaves"/>); false: they
    /// pass it, as the game's do (door parts are in none of their masks).
    /// </summary>
    public bool GatesStopShots { get; init; }

    /// <summary>
    /// An animal fighting with a weapon drawn from its manufacturer (the Swamp Turtle) picks the elephant creature techniques (Meitou fix); false:
    /// its weapon's own, whose clips its skeleton lacks, as the game does.
    /// </summary>
    public bool AnimalMovesFix { get; init; }

    /// <summary>
    /// A person whose only unarmed attacks need an arm that is out kicks instead (Meitou fix); false: it finds no attack and never swings, as the
    /// game does.
    /// </summary>
    public bool ArmOutKickFix { get; init; }

    /// <summary>
    /// Most bolts left stuck in the world per bolt mesh (the original's <c>harpoonLimit</c> setting, 10 to 10000).
    /// </summary>
    public int StuckLimit { get; init; } = RangedTuning.DefaultStuckLimit;
}
