using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Combat;

/// <summary>
/// Melee combat (docs/simulation.md "Combat", docs/game/combat.md). One system, three parts per tick:
/// <list type="bullet">
/// <item><b>Act</b> (parallel, per character, reading the last tick's <see cref="CombatSlot"/> array and the table's previous state, writing only its
/// own): the medical tick; a defender looks for blows coming at it and picks a reaction (block roll, wrong-direction block on a failure, dodge for
/// fists); an attacker keeps its swing going and, when the animation reaches a blow's <c>anim blocked frame</c>, emits a <see cref="BlowEffect"/> to
/// the target; a free attacker in reach picks a technique and starts it.</item>
/// <item><b>Apply</b> (serial, in the commit's order: target, source, system, sequence): the outcome from the defender's reaction progress
/// ("blocked", "dodged" or "hit", combat.md), then for a hit the damage packet, part choice, armour, toughness and the medical hit, a stagger for a
/// heavy hit, and XP for both sides.</item>
/// <item><b>Move</b>: faces the target, or as its swing, defence or stumble has it, and, with <see cref="CombatOptions.SelfApproach"/>, walks up
/// to the target.</item>
/// </list>
/// Everything random is a function of (seed, character, kind, counter) so the result does not depend on the thread count. Stats, bodies and gear
/// change only here in the commit and in the owner's own Act (the medical tick); other characters only read the <see cref="CombatSlot"/> copy.
/// </summary>
public sealed partial class CombatSystem : ITickSystem, IStateHashed, ITaskOwner, ITaskHandler, IOrderOwner, ICharacterDeathObserver
{
    /// <summary>
    /// The <see cref="Effect.Kind"/> of a blow: <c>Arg</c> is the blow (1 or 2) and <c>Amount</c> the attacker's attack number.
    /// </summary>
    public const int BlowEffect = 1;

    /// <summary>
    /// The chance that an attack on a character getting up with its fight off knocks it back down, and for how long (<c>AI::underMeleeAttack</c>, 0.1
    /// and 10.0, <b>Verified</b>).
    /// </summary>
    public const float KnockDownChance = 0.1f, KnockDownSeconds = 10;

    /// <summary>
    /// The techniques the fights choose from (<see cref="PunchReachFix"/> may change their reach) and the same as the data wrote them.
    /// </summary>
    readonly CombatTechnique[] _techniques, _asWritten;
    /// <summary>
    /// The combat CONSTANTS (attack slots, rates, reaches).
    /// </summary>
    readonly CombatConstants _combat;
    /// <summary>
    /// The CONSTANTS the medical hits and the XP read.
    /// </summary>
    readonly GameConstants _constants;
    /// <summary>
    /// The body options the medical hits get.
    /// </summary>
    readonly BodyOptions _options;
    /// <summary>
    /// The clip lengths of the techniques by skeleton.
    /// </summary>
    readonly AnimationLengths _lengths;
    /// <summary>
    /// The XP rates of the fights.
    /// </summary>
    readonly XpService _xp;
    /// <summary>
    /// The resolved blows (<see cref="Log"/>), filled while <see cref="CombatOptions.RecordLog"/> is on.
    /// </summary>
    readonly List<CombatLogEntry> _log = [];
    /// <summary>
    /// The medical events of the hit being applied; one list for every hit, as Apply is serial.
    /// </summary>
    readonly List<MedicalEvent> _hitEvents = [];
    /// <summary>
    /// The fight states as of the last tick: what every Act reads.
    /// </summary>
    CombatSlot[] _read = [];
    /// <summary>
    /// The fight states being written this tick; swapped with <see cref="_read"/> in the slow world.
    /// </summary>
    CombatSlot[] _write = [];
    /// <summary>
    /// The value behind <see cref="PunchReachFix"/>.
    /// </summary>
    bool _punchReachFix;

    /// <summary>
    /// The tick whose schedule copied the state arrays last.
    /// </summary>
    long _scheduledTick = -1;
    /// <summary>
    /// The tick whose slow world swapped the state arrays last.
    /// </summary>
    long _swappedTick = -1;
    /// <summary>
    /// The tick whose <see cref="_index"/> was built last, and the table high water it was built for.
    /// </summary>
    long _indexedTick = -1;
    /// <summary>
    /// <see cref="CharacterTable.LifecycleVersion"/> at the last <see cref="Sync"/> pass (-1: never).
    /// </summary>
    long _syncedLifecycle = -1;
    /// <summary>
    /// The character table high water <see cref="_index"/> was built for on <see cref="_indexedTick"/>.
    /// </summary>
    int _indexedSize;
    /// <summary>
    /// The entries the alerts put on the engaged lists (<see cref="PushAlerted"/>).
    /// </summary>
    readonly AlertedAttackers _alerted = new();
    /// <summary>
    /// Who holds each character's attack slots.
    /// </summary>
    readonly AttackSlotTable _attackSlots = new();

    #region Configuration

    /// <summary>
    /// The squad memory (set by the standard systems): the damage floater reads the active squad's TEMP ENEMY / TEMP ALLY
    /// tags (<c>FUN_1406508d0</c>).
    /// </summary>
    public Dialogue.SquadMemory? Memory { get; set; }

    /// <summary>
    /// A combat system over <paramref name="techniques"/> with the game's constants, the body options and the clip lengths;
    /// <paramref name="settings"/> null: the defaults.
    /// </summary>
    public CombatSystem(
        IEnumerable<CombatTechnique> techniques,
        CombatConstants combat,
        GameConstants constants,
        BodyOptions options,
        AnimationLengths lengths,
        CombatOptions? settings = null)
    {
        this._techniques = [.. techniques];
        _asWritten = [.. this._techniques];
        this._combat = combat;
        this._constants = constants;
        this._options = options;
        this._lengths = lengths;
        Settings = settings ?? new CombatOptions();
        UseAttackSlots(Settings.AttackSlots);
        GunnerFacesBarrel = Settings.GunnerFacesBarrel;
        PunchReachFix = Settings.PunchReachFix;
        AnimalMovesFix = Settings.AnimalMovesFix;
        ArmOutKickFix = Settings.ArmOutKickFix;
        TurretAssault = Settings.TurretAssault;
        IndoorTargetsNeedSight = Settings.IndoorTargetsNeedSight;
        GatesStopShots = Settings.GatesStopShots;
        StuckLimit = Math.Clamp(Settings.StuckLimit, RangedTuning.MinStuckLimit, RangedTuning.MaxStuckLimit);
        _xp = new XpService(constants, options);
    }

    /// <summary>
    /// The combat options it was made with.
    /// </summary>
    public CombatOptions Settings { get; }

    /// <summary>
    /// How many enemies may melee one target at once, before the target race's <c>extra attack slots</c>: CONSTANTS <c>max num attack slots</c> (1,
    /// Faithful) unless a setting changes it.
    /// </summary>
    public int AttackSlots { get; set; }

    /// <summary>
    /// Sets <see cref="AttackSlots"/> to a setting's value, or to the loaded CONSTANTS <c>max num attack slots</c> for null (the Faithful meaning,
    /// <c>FUN_1406661d0</c>, <b>Verified</b>), clamped to 1..<see cref="MaxAttackSlots"/> as the original's <c>CombatClass</c> constructor does.
    /// </summary>
    public void UseAttackSlots(int? slots) => AttackSlots = Math.Clamp(slots ?? _combat.MaxNumAttackSlots, 1, MaxAttackSlots);

    /// <summary>
    /// What <see cref="UseAttackSlots"/> takes for null under the game data <paramref name="db"/>: its CONSTANTS <c>max num attack slots</c>, clamped.
    /// </summary>
    public static int LoadedAttackSlots(GameDatabase db) => Math.Clamp(CombatConstants.FromDatabase(db).MaxNumAttackSlots, 1, MaxAttackSlots);

    /// <summary>
    /// Stuck bolts kept in the world per bolt mesh (the settings' <c>harpoonLimit</c>, <see cref="CombatOptions.StuckLimit"/>): past it the one that
    /// flew longest goes (<c>FUN_14043acf0</c>).
    /// </summary>
    public int StuckLimit
    {
        get => _projectiles.StuckLimit;
        set => _projectiles.StuckLimit = value;
    }

    /// <summary>
    /// Kept for compiled mods. Defences always start on the tick they are chosen.
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public bool LateDefences
    {
        get => false;
        set { }
    }

    /// <summary>
    /// A turret's gunner faces along the barrel as the gun turns (<see cref="CombatOptions.GunnerFacesBarrel"/>); off is the game's facing.
    /// </summary>
    public bool GunnerFacesBarrel { get; set; }

    /// <summary>
    /// An animal whose natural weapon was drawn from its manufacturer (<see cref="Fighter.WeaponDrawn"/>, the Swamp Turtle) picks its attacks and
    /// defences from the elephant creature techniques, whose <c>attack1</c> / <c>attack2</c> clips its skeleton plays (<see
    /// cref="CombatOptions.AnimalMovesFix"/>, Meitou fix; docs/game/animals.md "Natural weapon"); off: its weapon's own, as the game does.
    /// </summary>
    public bool AnimalMovesFix { get; set; }

    /// <summary>
    /// A person left with no attack at any distance, as one whose only unarmed attacks at its skill strike with an arm that is out, takes the
    /// lowest unarmed attacks beyond its skill that need no such arm (<see cref="AttackQuery.ArmOutKick"/>, <see cref="CombatOptions.ArmOutKickFix"/>,
    /// Meitou fix; docs/game/combat.md "Attack technique choice"); off: it never swings, as the game does.
    /// </summary>
    public bool ArmOutKickFix { get; set; }

    /// <summary>
    /// A harpoon from a player gunner's turret that hits its intended victim books an Assault as Attack Unprovoked does, under the same gates
    /// (<see cref="Crime.CrimeSystem.Assault"/>: not on a victim already fighting, a bandit, a hostile faction) (<see
    /// cref="CombatOptions.TurretAssault"/>, Meitou fix; docs/game/economy.md "Turret fire"); off: no crime, as the game does.
    /// </summary>
    public bool TurretAssault { get; set; }

    /// <summary>
    /// A turret or crossbowman leaves alone a target inside another building that it does not see now (<see cref="CombatOptions.IndoorTargetsNeedSight"/>,
    /// Meitou fix; docs/game/combat.md "Line of fire and the hit shape"); off: the line of fire alone decides, as the game does.
    /// </summary>
    public bool IndoorTargetsNeedSight { get; set; }

    /// <summary>
    /// A gate's leaf that is not open stops the lines of fire, the closing ray and bolts (<see cref="CombatOptions.GatesStopShots"/>, Meitou option;
    /// docs/game/combat.md "Line of fire and the hit shape"); off: they pass it, as the game's do.
    /// </summary>
    public bool GatesStopShots { get; set; }

    /// <summary>
    /// A fist attack whose <c>attack distance</c> is negative but above -100 (base data: "ma badpunch", -4, the only punch up to martial arts 20)
    /// reads it as positive (<see cref="CombatOptions.PunchReachFix"/>, Meitou fix; docs/game/combat.md "Attack technique choice"); off: as written,
    /// as the game does.
    /// </summary>
    public bool PunchReachFix
    {
        get => _punchReachFix;
        set
        {
            _punchReachFix = value;
            for (int t = 0; t < _techniques.Length; t++)
            {
                bool reads = value && _asWritten[t] is { IsBlock: false, IsDodge: false, AttackDistance: < 0 and > -100 } w
                    && (w.Kinds & WeaponKinds.Unarmed) != 0;
                _techniques[t] = reads ? _asWritten[t] with { AttackDistance = -_asWritten[t].AttackDistance } : _asWritten[t];
            }
        }
    }

    /// <summary>
    /// The buildings' collision that stops bolts and lines of fire (the ragdolls' environment, <see cref="SolidHits"/>); null: the terrain only.
    /// </summary>
    public Ragdolls.IRagdollEnvironment? Buildings { get; set; }

    /// <summary>
    /// The live relation table (<c>PopulationData.Relations</c>) that says who is an enemy; null: everyone of another faction is (hand-built
    /// test worlds).
    /// </summary>
    public FactionRelations? Relations { get; set; }

    /// <summary>
    /// The relation events of the landed blows (<see cref="FactionDeeds.Blow"/>); null: blows change no relation (hand-built test worlds).
    /// </summary>
    public FactionDeeds? Deeds { get; set; }

    /// <summary>
    /// What the code mods add (their combat moves, <see cref="ModMove"/>); null: none. Set before the first tick.
    /// </summary>
    public SimulationExtensions? Extensions
    {
        get;
        set
        {
            field = value;
            _modMoves = value is { CombatMoves.Count: > 0 } mods ? new ModCombatMoves(mods.CombatMoves) : null;
        }
    }

    /// <summary>
    /// The mods' combat moves with this world's faults; null without any.
    /// </summary>
    ModCombatMoves? _modMoves;

    /// <summary>
    /// The crime system the player's assaults and hits on the police are reported to (null: no crimes).
    /// </summary>
    public Crime.CrimeSystem? Crimes { get; set; }

    /// <summary>
    /// Picks the hit reaction clip of a hit (set by the animation system, which owns the clips): the defender, the hit part's LOCATIONAL_DAMAGE id,
    /// big stumble, the side (0 front, 1 rear) and a roll in [0, 1); returns the clip (an animation library index) and its length in seconds, or null
    /// when none fits. Null: hits play no clip.
    /// </summary>
    public Func<CharacterCold, string, bool, int, float, (int Clip, float Seconds)?>? StumbleChooser { get; set; }

    /// <summary>
    /// How long the get-up clip plays (the animation system sets it from <c>standing up 3</c>: its length to <c>GetUpEnd</c> over the record's play
    /// speed); 0: no get-up. A ragdoll's bone blend comes before it.
    /// </summary>
    public float GetUpClipSeconds { get; set; }

    /// <summary>
    /// How long an animal's get-up clip plays (set by the animation system, which owns the clips): an animal's <c>Task_GetUp</c> plays one of its
    /// idles (<c>AnimationClassAnimal</c> slot <c>+0xd8</c> returns <c>getIdleAnimation</c>), the one the roll in [0, 1) draws, to <c>GetUpEnd</c>
    /// over its play speed; 0 when it has no idle. Null for a character that is no animal, which takes <see cref="GetUpClipSeconds"/>.
    /// </summary>
    public Func<CharacterCold, float, float?>? AnimalGetUpSeconds { get; set; }

    /// <summary>
    /// The outdoor sight a fighter senses a current target within (before the race's multiplier; <see cref="AggroSettings.SightRange"/>'s default).
    /// </summary>
    public float SenseRange { get; set; } = AggroSystem.OutdoorSight;

    /// <summary>
    /// The techniques the fights choose from.
    /// </summary>
    public IReadOnlyList<CombatTechnique> Techniques => _techniques;

    /// <summary>
    /// The resolved blows so far (when <see cref="CombatOptions.RecordLog"/> is on).
    /// </summary>
    public IReadOnlyList<CombatLogEntry> Log => _log;

    #endregion

    #region State

    /// <summary>
    /// Whom the character in <paramref name="slot"/> (of <paramref name="generation"/>) fights as of the last tick (slot -1: nobody); a cheap read of
    /// <see cref="StateOf"/>, any thread after Schedule.
    /// </summary>
    public (int Slot, int Generation) TargetOf(int slot, int generation) =>
        (uint)slot < (uint)_read.Length && _read[slot].Generation == generation
            ? (_read[slot].TargetSlot, _read[slot].TargetGeneration)
            : (-1, 0);

    /// <summary>
    /// The combat state of a character as of the last finished tick (default when it has none).
    /// </summary>
    public CombatSlot StateOf(CharacterId id) =>
        id.Slot >= 0 && id.Slot < _read.Length && _read[id.Slot].Generation == id.Generation ? _read[id.Slot] : CombatSlot.Fresh(id.Generation);

    /// <summary>
    /// Whether the character in <paramref name="slot"/> fights one of <paramref name="faction"/>'s player characters as of the last tick (the
    /// <c>fightsPlayer</c> of <c>CharacterFacts.HostileToPlayer</c>).
    /// </summary>
    public bool FightsFaction(World world, int slot, CharacterCold cold, PlayerFaction faction) =>
        FoughtFaction(world, world.Characters.Next, slot, cold) == faction;

    /// <summary>
    /// The human faction whose player character the character in <paramref name="slot"/> fights, its target checked alive in
    /// <paramref name="state"/> (the tick's <see cref="CharacterTable.Next"/>, or a publish's <see cref="CharacterTable.Previous"/>); null when it
    /// fights none. One faction at most: an ally's fight is not the faction's (<see cref="FightsFaction"/>).
    /// </summary>
    internal PlayerFaction? FoughtFaction(World world, ReadOnlySpan<CharacterHot> state, int slot, CharacterCold cold)
    {
        var table = world.Characters;
        if (!cold.InCombat || StateOf(table.IdOf(slot)) is not { TargetSlot: >= 0 and var fought } fight) return null;
        if (fought >= state.Length || !state[fought].Alive || state[fought].Generation != fight.TargetGeneration) return null;

        return table.Cold(fought) is { IsPlayer: true } target ? world.Players.OfCharacter(target) : null;
    }

    /// <summary>
    /// The clip playback speed of <paramref name="tech"/> in clip seconds per second (<c>anim speed mult</c> x <see cref="PlayRate"/>; the layer's
    /// +0x40 in <c>FUN_1405b7800</c> / <c>FUN_1405b7600</c>).
    /// </summary>
    internal float TechniqueSpeed(World world, CharacterId id, CharacterCold cold, CombatTechnique tech, bool attack) =>
        MathF.Max(tech.AnimSpeedMult, 0.1f) * ((uint)id.Slot < (uint)world.Characters.Previous.Length ? PlayRate(world, id.Slot, cold, tech, attack) : 1);

    /// <summary>
    /// The technique a character is playing and its progress (0 to 1), for the animation layer; null when it is not attacking or reacting.
    /// </summary>
    public (CombatTechnique Technique, float Progress, bool IsAttack)? Playing(CharacterId id, long tick)
    {
        var s = StateOf(id);
        if (s.AttackTech >= 0 && s.AttackTicks > 0)
            return (_techniques[s.AttackTech], Math.Clamp((tick - s.AttackStart) / s.AttackLength, 0, 1), true);

        if (s.ReactTech >= 0 && s.ReactTicks > 0)
            return (_techniques[s.ReactTech], Math.Clamp((tick - s.ReactStart) / s.ReactLength, 0, 1), false);

        return null;
    }

    /// <summary>
    /// The first mod's move (<see cref="SimulationExtensions.CombatMoves"/>) for a character the combat system holds in no move or reaction of its
    /// own (not attacking, blocking, dodging, stunned, stumbling or down, as of the last finished tick); null without one. Parallel-safe.
    /// </summary>
    public CombatMove? ModMove(World world, CharacterId id, long tick)
    {
        if (_modMoves is not { } mods) return null;
        if (HeldBy(StateOf(id), tick) != ModMoveBlock.None) return null;

        return mods.Move(world, id, tick);
    }

    /// <summary>
    /// What keeps a mod's move off the character at the world's tick, as the animation decides (<c>AnimationSystem.TechniqueOf</c>: a technique
    /// or crossbow pose of its own, being carried or getting up, then <see cref="ModMove"/>'s own tests), from state as of the last finished
    /// tick; <see cref="ModMoveBlock.None"/> when a mod's move would play. Read only, so any phase may ask: a mod whose clip stands for work in
    /// progress (a repair) cancels that work when this turns other than None (docs/modding.md "Combat moves").
    /// </summary>
    public ModMoveBlock ModMoveBlockOf(World world, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || !table.Previous[slot].Alive || table.Cold(slot) is not { } cold)
            return ModMoveBlock.Gone;

        long tick = world.Tick;
        if (Playing(id, tick) is { } playing) return playing.IsAttack ? ModMoveBlock.Attacking : ModMoveBlock.Reacting;
        if (RangedPoseOf(id, tick, world.StepSeconds(slot)) is not null) return ModMoveBlock.RangedPose;
        if (!cold.CarriedBy.IsNone) return ModMoveBlock.Carried;
        if (CharacterFacts.GettingUp(cold, tick)) return ModMoveBlock.GettingUp;

        return HeldBy(StateOf(id), tick);
    }

    /// <summary>
    /// The combat state that keeps a mod's move off (<see cref="ModMove"/>): down, a swing or reaction of its own, a stumble, a stun.
    /// </summary>
    internal static ModMoveBlock HeldBy(in CombatSlot s, long tick)
    {
        if (s.Down) return ModMoveBlock.Down;
        if (s.AttackTech >= 0) return ModMoveBlock.Attacking;
        if (s.ReactTech >= 0) return ModMoveBlock.Reacting;
        if (s.StumbleClip >= 0 && tick < s.StunUntil) return ModMoveBlock.Stumbling;

        return tick < s.StunUntil ? ModMoveBlock.Stunned : ModMoveBlock.None;
    }

    /// <summary>
    /// Adds every slot's fight state and zone hits, the log's length, the bolts, the turret manning and the mods' faulted combat moves to
    /// <paramref name="hasher"/>.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_read.Length);
        for (int i = 0; i < _read.Length; i++)
        {
            _read[i].Hash(ref hasher);
            _zones.Hash(ref hasher, i);
        }

        hasher.Add(_log.Count);
        _alerted.Hash(ref hasher);
        _attackSlots.Hash(ref hasher);
        _projectiles.Hash(ref hasher);
        _turretManning.Hash(ref hasher);
        _modMoves?.Hash(ref hasher);
    }

    /// <summary>
    /// Ensures <see cref="_read"/> and <see cref="_write"/> cover the character table and resets slots whose generation changed; returns whether any
    /// slot changed.
    /// </summary>
    bool Sync(CharacterTable table)
    {
        int n = table.HighWater;
        if (_syncedLifecycle == table.LifecycleVersion && _read.Length >= n && _inFight.Length >= _read.Length) return false;

        if (_read.Length < n) GrowStateArrays(n);
        if (_inFight.Length < _read.Length) _inFight = new bool[_read.Length];
        if (_aggressiveTask.Length < _read.Length) Array.Resize(ref _aggressiveTask, _read.Length);

        bool changed = false;
        var next = table.Next;
        for (int i = 0; i < n; i++)
        {
            int generation = next[i].Alive ? next[i].Generation : -1;
            if (_read[i].Generation == generation) continue;

            _read[i] = CombatSlot.Fresh(generation);
            _zones.Clear(i);
            _attackSlots.Forget(i);
            changed = true;
        }

        _syncedLifecycle = table.LifecycleVersion;
        return changed;
    }

    /// <summary>
    /// Grows both state arrays (and the zones) to <paramref name="n"/> slots at least, doubling; the new slots are fresh and empty.
    /// </summary>
    void GrowStateArrays(int n)
    {
        int size = Math.Max(n, _read.Length * 2);
        int old = _read.Length;
        Array.Resize(ref _read, size);
        Array.Resize(ref _write, size);
        for (int i = old; i < size; i++)
        {
            _read[i] = CombatSlot.Fresh(-1);
            _write[i] = CombatSlot.Fresh(-1);
        }

        _zones.Resize(size);
    }

    /// <summary>
    /// The combat state as of now in a serial phase: <c>read</c> in the inputs (and between ticks) and after this tick's swap, <c>write</c> from the
    /// schedule until the swap.
    /// </summary>
    CombatSlot[] Live(World world) =>
        world.Characters.Phase is TablePhase.Inputs or TablePhase.Outside
            || world.Characters.Phase == TablePhase.SlowWorld && _swappedTick == world.Tick
            ? _read
            : _write;

    #endregion

    #region Orders and inputs

    /// <summary>
    /// Takes the fight orders: attacks, shoot-at orders, stops, and the moves and follows that replace a fight.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        var table = world.Characters;
        Sync(table);
        world.Players.Sparring.Step(world, this);

        int now = (int)world.Tick;
        foreach (var command in commands)
        {
            switch (command)
            {
                case SparCommand spar:
                    world.Players.Sparring.Handle(world, this, spar);
                    break;
                case AttackOrder order:
                    AttackOrderInput(world, table, order, now);
                    break;
                case ShootAtOrder shoot:
                    ShootAtInput(world, table, shoot);
                    break;
                case StopCommand stop:
                    foreach (var id in stop.Characters) LeaveFight(world, id, force: true);
                    break;

                // A move or follow order replaces the fight (the original's new task drops the fight task, and a new movement goal clears the
                // stance): the runner neither swings at a chaser that comes into reach nor defends; its weapon stays out until it idles
                // (docs/game/combat.md "Fight lifecycle and orders").
                case MoveOrder { Queued: false } move:
                    foreach (var id in world.Ordered(move, move.Characters)) LeaveFight(world, id);
                    break;
                case FollowOrder { Queued: false } follow:
                    foreach (var id in world.Ordered(follow, follow.Characters))
                        if (id != follow.Target) LeaveFight(world, id);
                    break;
            }
        }
    }

    /// <summary>
    /// The attack order's input: each attacker either queues the player's pick or starts its fight at once, and an assault is booked for the ones
    /// that fight.
    /// </summary>
    void AttackOrderInput(World world, CharacterTable table, AttackOrder order, int now)
    {
        if (OfferWarForAttack(world, table, order)) return;

        // NPC relations change through blows (Deeds). Between clans, an unprovoked fight declares war when it starts. Other attacks can be an
        // assault. Whether the victim is in melee combat mode is read before the order engages anyone.
        bool victimFighting = VictimFighting(table, order.Target);
        foreach (var id in order.Attackers)
        {
            // The player's pick (row 5) and Attack All (row 16) are orders: they go into the attacker's queue. Another fight (a reaction's, a
            // goal's) starts at once.
            if (order.Picked || order.All)
            {
                if (table.TryResolveNext(id, out int a))
                {
                    if (!order.Queued && world.Players.Sparring.Opponent(a) is { } opponent)
                    {
                        if (!order.Unprovoked && table.TryResolveNext(order.Target, out int target) && target == opponent
                            && !HasSparOrder(table.Cold(a)!, order.Target))
                            OrderSpar(world, a, order.Target);

                        continue;
                    }

                    var row = order.All ? TaskType.AttackEnemies
                        : order.Unprovoked ? TaskType.UnprovokedFocusedMeleeAttack : TaskType.FocusedMeleeAttack;
                    var entry = new OrderEntry(row, this)
                    {
                        Target = order.Target,
                        Seat = order.Seat,
                        Detail = order.All ? null : new PickedAttack(order, victimFighting, world.Tick),
                    };
                    PlayerOrders.Give(world, a, entry, order.Queued);
                }

                continue;
            }

            if (Engage(world, table, id, order, now)) Assaulted(world, table, id, order, victimFighting);
        }
    }

    /// <summary>
    /// A picked unprovoked attack blocked by mutual war proposes war between the two factions once for the selection.
    /// Leave attacks that can proceed in the PvP zone to the normal order queue.
    /// </summary>
    static bool OfferWarForAttack(World world, CharacterTable table, AttackOrder order)
    {
        if (!order.Picked || !order.Unprovoked || !world.Players.MutualWar || world.Players.Mode != PlayerMode.FreeClans) return false;
        if (!table.TryResolveNext(order.Target, out int target) || table.Cold(target) is not { IsPlayer: true } victim) return false;
        if (world.Players.SeatOf(order) is not { Faction: { } own } || world.SystemOf<Population.PopulationSystem>() is not { Data: var data })
            return false;

        bool blocked = false;
        foreach (var id in world.Ordered(order, order.Attackers))
        {
            if (!table.TryResolveNext(id, out int slot) || world.Players.OfCharacter(table.Cold(slot)) != own) continue;
            if (!ClanShield.Shields(world, slot, target)) return false;

            blocked = true;
        }

        if (!blocked) return false;

        var proposal = new WarDeclareBlocCommand(victim.Faction, IncludeAllies: false) { Seat = order.Seat, Tick = order.Tick };
        world.Players.Wars.Apply(world, data, proposal);

        return true;
    }

    /// <summary>
    /// The shoot-at order's input: each of the player's characters listed gets order 235 through its queue (<see cref="ShootAt"/>, the giver
    /// <c>FUN_1407f9e20</c>), the queue cleared unless <see cref="OrderCommand.Queued"/>; one that mans no turret holds it blocked. An appended one
    /// equal to one queued is refused (the push <c>FUN_140508380</c>, its zero point, <c>FUN_14050be30</c>).
    /// </summary>
    static void ShootAtInput(World world, CharacterTable table, ShootAtOrder shoot)
    {
        bool npcs = world.Players.SeatOf(shoot)?.ControlNpcs == true;
        foreach (var id in world.Ordered(shoot, shoot.Gunners))
        {
            if (!table.TryResolveNext(id, out int g) || table.Cold(g) is not { } cold) continue;
            if (!cold.IsPlayer && !npcs) continue;
            if (shoot.Queued && cold.OrderQueue.Any(e => e.Row == TaskType.ShootAtTarget && e.Target == shoot.Target)) continue;

            PlayerOrders.Give(world, g, ShootAt.Order(shoot.Target), shoot.Queued);
        }
    }

    /// <summary>
    /// Queues and starts a focused melee attack order for a consensual sparring match (<see cref="Sparring"/>), so the chooser's order step holds
    /// the fighter in combat against jobs and 14 Idleness sheathing. False when the order cannot start.
    /// </summary>
    internal bool OrderSpar(World world, int slot, CharacterId target)
    {
        var table = world.Characters;
        var me = table.IdOf(slot);
        var order = new AttackOrder([me], target) { Picked = true, Tick = world.Tick, Source = TaskSource.Order, Cause = "sparring" };
        var entry = new OrderEntry(TaskType.FocusedMeleeAttack, this)
        {
            Target = target,
            Detail = new PickedAttack(order, false, world.Tick, Sparring: true),
        };

        return PlayerOrders.Give(world, slot, entry, queued: false, show: false).CanRun
            && table.Cold(slot) is { InCombat: true } cold && cold.Running?.Target == target && HasSparOrder(cold, target);
    }

    /// <summary>
    /// Whether <paramref name="cold"/>'s front order is a sparring attack on <paramref name="opponent"/>.
    /// </summary>
    internal static bool HasSparOrder(CharacterCold cold, CharacterId opponent) =>
        cold.OrderQueue.Front is { Row: TaskType.FocusedMeleeAttack, Detail: PickedAttack { Sparring: true } } front && front.Target == opponent;

    /// <summary>
    /// Drops a sparring attack order from <paramref name="slot"/>'s queue when its match ends, leaving any replacement order untouched.
    /// </summary>
    internal static void DropSparOrder(World world, int slot, CharacterId opponent)
    {
        if (world.Characters.Cold(slot) is { } cold && HasSparOrder(cold, opponent)) cold.OrderQueue.PopFront();
    }

    /// <summary>
    /// The fight of an Assault order (101, 248: <see cref="Ai.EngineOrders"/>, serial): the character in <paramref name="slot"/> attacks the member
    /// its finder picked, the task's row the order's; also Attack All's. False when it cannot fight.
    /// </summary>
    internal bool EngageOrder(World world, int slot, CharacterId pick, TaskType row, string cause)
    {
        var table = world.Characters;
        Sync(table);
        var me = table.IdOf(slot);
        var order = new AttackOrder([me], pick) { Tick = world.Tick, Source = TaskSource.Order, Cause = cause, Finder = true };

        return Engage(world, table, me, order, (int)world.Tick, row);
    }

    /// <summary>
    /// Starts the fight of <paramref name="attacker"/> on the order's target through <see cref="TaskStart.Start"/>: row 5 (a target the player
    /// picked: the order), 13 Attacking attackers of (a defence: a reaction) or 16 Attacking enemies (a goal's fight; an NPC's engine fight,
    /// <see cref="AttackOrder.Source"/>), or <paramref name="ordered"/>, an NPC order's row. False when it cannot fight.
    /// </summary>
    bool Engage(World world, CharacterTable table, CharacterId attacker, AttackOrder order, int now, TaskType? ordered = null)
    {
        var target = order.Target;
        if (!table.TryResolveNext(attacker, out int a) || !CanEngage(world, a, target, now, order.Picked, order.Defensive, order.Finder))
            return false;

        var cold = table.Cold(a)!;
        int t = target.Slot;
        var (row, source) = ordered is { } own
            ? (own, TaskSource.Order)
            : order.Picked
            ? (order.Unprovoked ? TaskType.UnprovokedFocusedMeleeAttack : TaskType.FocusedMeleeAttack, TaskSource.Order)
            : order.Defensive
                ? (TaskType.AttackAttackersOf, TaskSource.Reaction)
                : (TaskType.AttackEnemies, TaskSource.Goal);
        var request = new TaskRequest(CharacterTask.Attack, order.Row ?? row, order.Source ?? source) { Target = target, Job = order.Job };
        // a fight re-ordered, or its goal's asked again after an end without a choice: not news
        bool again = order.Resumes || table.Next[a].Task == (byte)CharacterTask.Attack && cold.Running?.Target == target;

        if (TaskStart.Start(world, a, request) != StartResult.Started) return false;
        if (order.Unprovoked) Diplomacy.Provoke(world, a, t);
        if (!again) world.Events.Fight(world, a, t, order.Cause ?? DefaultCause(order));
        return true;
    }

    /// <summary>
    /// Whether <see cref="Engage"/> starts the fight of the character in <paramref name="a"/> on <paramref name="target"/> now: also the check of the
    /// orders whose finder picks whom they fight (16, 101, 248), so one that would be refused waits queued (its plan fails) and is not lost by a
    /// start that starts nothing. Under those (<paramref name="finder"/>) a fighter in deep water itself may start, as such a fight goes on in it
    /// (<see cref="FightSwimBarred"/>). A pure read; serial phases.
    /// </summary>
    internal static bool CanEngage(World world, int a, CharacterId target, long now, bool picked = false, bool defensive = false, bool finder = false)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(target, out int t) || a == t) return false;

        var cold = table.Cold(a)!;
        var tc = table.Cold(t)!;
        if (cold.Fighter is null || cold.Stats is null || cold.Medical is null || cold.Race is null || tc.Medical is null) return false;
        if (cold.Medical.Incapacitated || tc.Medical.Incapacitated) return false;

        // a carried mate does not fight (a prisoner neither: rows 5, 13 and 16 are not registered for the imprisoned; it may still be attacked,
        // engine choice)
        if (!cold.CarriedBy.IsNone) return false;

        // A fighter turns on no one it found no path to lately unless the player picked it (isPathImpossible in every finder's score,
        // docs/game/combat.md "Target score"): a mate that is called in on a sighting or an attack and cannot reach the enemy (a cage, a locked room)
        // would otherwise stand at the nearest spot for ever.
        if (!picked && PursuitSystem.PathImpossible(cold, target, now)) return false;

        if (world.ResidentLeash.Refuses(world, table.Next, cold, t)) return false;

        // No melee row runs on a target in deep water, nor row 4 for a fighter in it (SwimBarred).
        if (SwimBarred(cold, tc, picked || finder)) return false;

        // A code mod may refuse the fight (docs/modding.md "Engagements").
        return world.CombatEngageFilters.Allows(world, a, t, EngageKind.Start, picked, defensive);
    }

    /// <summary>
    /// The event log's cause of a fight whose order gives none: the player's pick, else an attack order with no cause (a battle's or
    /// a tool's).
    /// </summary>
    static string DefaultCause(AttackOrder order) =>
        order.Picked
            ? "the player's order"
            : "an attack order (a battle's or a tool's)";

    /// <summary>
    /// Whether the victim is in melee combat mode, read before an order engages anyone (an attack on a fighting character is a lesser assault).
    /// </summary>
    bool VictimFighting(CharacterTable table, CharacterId target) =>
        table.TryResolveNext(target, out int vs) && table.Cold(vs) is { } vc && IsInCombatMode(table, target, vc, melee: true, ranged: false);

    /// <summary>
    /// The order itself changes no relation (the original's relation events come from the blows, Deeds). Only Attack Unprovoked (row 61) is an
    /// assault at its start (<c>FUN_140334070</c>) and marks the attacker ordered whether or not the booking passes (<c>FUN_14033c1e0</c>); rows 5,
    /// 4, 13 and 16 do neither (<b>Verified</b>, flag <c>+0x98</c> of the task).
    /// </summary>
    void Assaulted(World world, CharacterTable table, CharacterId attacker, AttackOrder order, bool victimFighting)
    {
        if (!order.Unprovoked || order.Defensive) return;

        if (Crimes is { } crimes && table.TryResolveNext(order.Target, out int victimSlot))
            crimes.Assault(world, attacker.Slot, victimSlot, victimFighting);

        if (table.Cold(attacker.Slot) is { } cold) cold.Ordered = true;
    }

    /// <summary>
    /// The player's attack order in a queue: the command, the victim's combat mode when it was given (read again when the order starts on a
    /// later tick), and whether it belongs to an active consensual sparring match (never saved).
    /// </summary>
    sealed record PickedAttack(AttackOrder Order, bool VictimFighting, long Tick, bool Sparring = false);

    /// <summary>
    /// The save kind of an order: Saved: the pick is rebuilt from its attacker and target; the victim's combat mode is read when the order starts (a
    /// tick that is never the world's). Sparring orders are runtime-only and are not saved.
    /// </summary>
    int IOrderOwner.SaveKind(OrderEntry order) => order.Detail is PickedAttack { Sparring: false } or null ? 0 : -1;

    /// <summary>
    /// The detail of a saved attack order: the pick rebuilt for 5 and 61; none for 4, an engine order's attack, and 16, whose finder picks.
    /// </summary>
    object? IOrderOwner.LoadDetail(World world, CharacterId self, TaskType row, int kind, CharacterId target) =>
        row is TaskType.FocusedMeleeAttack or TaskType.UnprovokedFocusedMeleeAttack ? Picked(world, self, row, target) : null;

    /// <summary>
    /// The pick of a saved attack order (5, 61), rebuilt from its attacker and target.
    /// </summary>
    static PickedAttack Picked(World world, CharacterId self, TaskType row, CharacterId target) =>
        new(new AttackOrder([self], target) { Picked = true, Unprovoked = row == TaskType.UnprovokedFocusedMeleeAttack, Tick = world.Tick }, false, -1);

    /// <summary>
    /// The attack order (row 5) needs a target that is there, awake and has a body (else it leaves the queue), and an attacker able to fight: a
    /// fighter, awake, not carried (<see cref="Engage"/>), and a target out of deep water (row 5's list B, <see cref="SwimBarred"/>; the order
    /// waits in the queue). Attack All (16) has a check of its own (<see cref="AggroSystem.AttackEntryCheck"/>).
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order)
    {
        if (order.Row == TaskType.AttackEnemies) return world.SystemOf<AggroSystem>()?.AttackEntryCheck(world, slot, order) ?? OrderCheck.Blocked();

        var table = world.Characters;
        if (!table.TryResolveNext(order.Target, out int t) || t == slot || table.Cold(t)!.Medical is not { Incapacitated: false })
            return OrderCheck.Gone;

        var cold = table.Cold(slot)!;
        bool able = cold is { Fighter: not null, Stats: not null, Race: not null, Medical.Incapacitated: false } && cold.CarriedBy.IsNone
            && !SwimBarred(cold, table.Cold(t), focused: true);

        return able ? OrderCheck.Run : OrderCheck.Blocked();
    }

    /// <summary>
    /// A started attack order is planned again each update: deep water that bars its fight ends the fight, and the order waits queued until it can
    /// run again (<see cref="FightSwimBarred"/>).
    /// </summary>
    bool IOrderOwner.StillHolds(World world, int slot, OrderEntry order) => !FightSwimBarred(world, slot);

    /// <summary>
    /// Whether deep water bars the running fight of an order (the plan step's list B test, <see cref="SwimBarred"/>), read on the task's own target:
    /// of 16, 101 and 248 the finder's pick, not the order's hand. Only a target in it does; a fighter that has to swim there goes on under any
    /// order. Engine choice: 4, 16, 101 and 248 fight as row 4, whose list B is read to end the fight of a swimming fighter too (state 139), which was
    /// not seen in the original; a squad sent across a river would stop in the middle of it.
    /// </summary>
    internal static bool FightSwimBarred(World world, int slot)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        var target = cold.Running is { } run && table.TryResolveNext(run.Target, out int t) ? table.Cold(t) : null;
        return SwimBarred(cold, target, focused: true);
    }

    /// <summary>
    /// The melee row of the character's kind: 227 for an animal, 4 for anyone else (rows 4 and 227 are registered for those kinds only). The one
    /// way to choose it.
    /// </summary>
    internal static TaskType MeleeRow(CharacterCold cold) =>
        SquadRegistry.IsAnimal(cold) ? TaskType.MeleeAttackAnimal : TaskType.MeleeAttack;

    /// <summary>
    /// Attack All (16) is asked again when its fight ends, until its desire is 0 (<see cref="OrderDesire"/>: its finder takes nobody any more).
    /// </summary>
    bool IOrderOwner.Repeats(World world, int slot, OrderEntry order) => order.Row == TaskType.AttackEnemies;

    /// <summary>
    /// Starts the attack order: the player's pick (5, 61) as it was given; an engine order's 4 Attacking (DA 29 outside the speaker's town) as a fight
    /// of that row with the order's provenance; 16 as the melee row (<see cref="MeleeRow"/>) on the enemy its finder
    /// picks now (row 16's effect 6 is that row's).
    /// </summary>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        var table = world.Characters;
        var id = table.IdOf(slot);
        if (order.Row == TaskType.AttackEnemies)
        {
            if (world.SystemOf<AggroSystem>()?.AttackEntryPick(world, slot) is { IsNone: false } foe)
                EngageOrder(world, slot, foe, MeleeRow(table.Cold(slot)!), "an order to attack all");
            return;
        }

        if (order.Detail is not PickedAttack picked)
        {
            Sync(table);
            var attack = new AttackOrder([id], order.Target)
            {
                Tick = world.Tick, Source = TaskSource.Order, Row = order.Row, Cause = "an order to attack",
            };
            Engage(world, table, id, attack, (int)world.Tick);
            return;
        }

        bool victimFighting = picked.Tick == world.Tick ? picked.VictimFighting : VictimFighting(table, order.Target);
        Sync(table);
        if (Engage(world, table, id, picked.Order, (int)world.Tick)) Assaulted(world, table, id, picked.Order, victimFighting);
    }

    #endregion

    #region Hit reactions

    /// <summary>
    /// <c>AI::underMeleeAttack</c> on <paramref name="t"/> getting up with its fight off (targeted by a melee attacker, or hit by a blow;
    /// <paramref name="counter"/> tells the attacks of one tick apart): a <see cref="KnockDownChance"/> roll knocks it out for
    /// <see cref="KnockDownSeconds"/> (its KO timer set). A shooter's target and a bolt go through the shot handler instead, which has no roll.
    /// Serial phases.
    /// </summary>
    internal void UnderAttackGettingUp(World world, int t, CharacterCold tc, ulong counter)
    {
        if (tc.InCombat || !CharacterFacts.GettingUp(tc, world.Tick) || tc.Medical is not { Incapacitated: false } medical) return;

        float roll = CombatRolls.Float(world.Seed, Rng.Key(world.Characters.IdOf(t)), CombatRoll.KnockDown, ((ulong)world.Tick << 32) ^ counter);
        if (roll >= KnockDownChance) return;

        medical.KnockOut(MedicalState.CapKoSeconds(KnockDownSeconds, world.MaxKoSeconds));
        tc.GettingUpUntil = 0;
        tc.StaggeredUntil = 0;
    }

    /// <summary>
    /// The hit path of <c>AI::underMeleeAttack</c> (a landed blow, <c>FUN_1404394f0</c>, testing <c>isInCombatMode(1, 1)</c>) and
    /// <c>AI::underRangedAttack</c> (a bolt, <c>FUN_140999d50</c>, testing melee <c>+0x130</c> alone so a shooter replans): when
    /// <paramref name="fightOff"/> holds and the victim is not getting up, an NPC asks the original's replan (vfunc 3,
    /// <see cref="Ai.AiMind.AskReplan"/>): its AI chooses afresh at the next tick, where its Self preservation weighs the attacker the hit made a
    /// threat (<see cref="AggroSystem.Force"/>). Serial phases.
    /// </summary>
    static void HitReplan(CharacterCold dc, long tick, bool fightOff)
    {
        if (fightOff && dc.Ai is { } mind && !CharacterFacts.GettingUp(dc, tick)) mind.AskReplan();
    }

    /// <summary>
    /// The same replan for one attacked on its fight's way through a door or wall (<see cref="Locks.LockSystem.BashesForFight"/>) or waiting for the
    /// check that gives it one (<see cref="PursuitSystem.BashesFirst"/>): the original's
    /// melee task does not run while the plan walks there and bashes, so its fight is off for both attack handlers (<c>FUN_140999f00</c>,
    /// <c>FUN_140999d50</c>, <b>Verified</b>), which skip one getting up. Its fight chooses its target again at once, the attacker among the
    /// candidates. The bash goes on while its door still leads to the pick (<see cref="BashServes"/>; <c>FUN_140506b10</c> keeps an equal task),
    /// else it ends. Serial phases.
    /// </summary>
    internal void BasherReplans(World world, int i, CharacterCold cold)
    {
        ref var s = ref Live(world)[i];
        bool bashes = Meitou.Simulation.Locks.LockSystem.BashesForFight(in world.Characters.Next[i], cold);
        if (!bashes && !WaitsToBash(world, i, cold, in s)) return;
        if (cold is not { Medical: { Incapacitated: false }, Fighter: not null } || CharacterFacts.GettingUp(cold, world.Tick)) return;

        int pick = ChooseTarget(world, i, s, cold);
        if (pick < 0 || pick == s.TargetSlot) return;

        if (bashes && !BashServes(world, i, cold, in s, pick)) Meitou.Simulation.Locks.LockSystem.StopBash(world.Characters, i, cold);
        s.PickTick = (int)world.Tick + PickTicks(world, cold);
        Retarget(ref s, pick, world.Characters.Previous[pick].Generation, (int)world.Tick);
        world.Characters.Next[i].TaskTime = 0;
    }

    /// <summary>
    /// Whether fighter <paramref name="i"/> has no bash yet, or none just now, while a shut door or gate keeps its melee fight from starting
    /// (<see cref="PursuitSystem.BashesFirst"/>).
    /// </summary>
    bool WaitsToBash(World world, int i, CharacterCold cold, in CombatSlot s) =>
        cold is { InCombat: true, Bashing: null } && world.Characters.Next[i].Task == (byte)CharacterTask.Attack
        && s.TargetSlot >= 0 && world.Characters.TryResolveNext(new CharacterId(s.TargetSlot, s.TargetGeneration), out int t)
        && PursuitSystem.BashesFirst(world, this, cold, in s, i, t);

    /// <summary>
    /// Whether the door or wall fighter <paramref name="i"/> bashes also shuts it from target <paramref name="t"/>: a house's door when the target is in
    /// that house (on the fighter's way out, <see cref="CharacterCold.DoorWay"/>, when it is not), a gate or wall when the way to the target is locked
    /// too (<see cref="PursuitSystem.BashesFirst"/>).
    /// </summary>
    bool BashServes(World world, int i, CharacterCold cold, in CombatSlot s, int t)
    {
        if (world.Fixtures.Find(cold.Bashing!) is not { IsGate: false } door) return PursuitSystem.BashesFirst(world, this, cold, in s, i, t);

        bool inside = door.Building == world.Sight.LocationBuildingOf(t);
        return cold.DoorWay is not null ? !inside : inside && PursuitSystem.BashesFirst(world, this, cold, in s, i, t);
    }

    #endregion

    #region Fight task

    /// <summary>
    /// The orders the engine gives a body (get-up, stumble, out of bed), their owner and act-out.
    /// </summary>
    public BodyOrders BodyOrders { get; } = new();

    /// <summary>
    /// Registers this system as the handler of the attack task, and the body orders' rows.
    /// </summary>
    public void RegisterTasks(TaskHandlers tasks)
    {
        tasks.Register(CharacterTask.Attack, this);
        foreach (var row in BodyOrders.Rows) tasks.Register(row, BodyOrders);
    }

    /// <summary>
    /// The fight's start (<c>initCombatMode</c>, <c>FUN_1406659b0</c> mode 0): sets the target (kept by a player's pick, rows 5 and 61), arms any
    /// stored <see cref="CombatSlot.DeadTicks"/> as <see cref="CombatSlot.PauseUntil"/>, and draws the weapon. Replacing a focused fight with another
    /// target or mode stops the running fight first (<c>FUN_1405c6ec0</c> -> mode 2 then mode 0); re-ordering the same fight leaves it running
    /// (<c>FUN_140506b10</c>).
    /// </summary>
    void ITaskHandler.Start(World world, int a, in TaskRequest request)
    {
        var table = world.Characters;
        Sync(table);
        var cold = table.Cold(a)!;
        var target = request.Target;
        int t = target.Slot, now = (int)world.Tick;
        bool picked = request.Row is TaskType.FocusedMeleeAttack or TaskType.UnprovokedFocusedMeleeAttack;
        bool between = _scheduledTick == world.Tick && _swappedTick != world.Tick;
        ref var s = ref (between ? ref _write[a] : ref _read[a]);
        bool kept = cold.InCombat && (!s.Picked && !picked || s.Picked && picked && s.TaskSlot == t && s.TaskGeneration == target.Generation);
        StartSlot(world, cold, ref s, t, target.Generation, picked, now);
        if (!kept) _attackSlots.Release(table.IdOf(a), TimedSlots(world, a), CharacterId.None, by: a);   // the start empties its slots (FUN_1406659b0 mode 0)
        if (!kept) (cold.Steer ??= new SteerState()).Begin(cold);
        if (between) _read[a] = s;
        _indexedTick = -1;

        // The fight's first path is asked for at once: the wait an idle or wandering character was in (3 to 10 s) is not the pursuit's repath timer
        // (PursuitSystem), and left in it the fighter stood there until it ran out.
        if (table.Next[a].Task != (byte)CharacterTask.Attack) table.Next[a].TaskTime = 0;
        table.SetTask(a, CharacterTask.Attack);
        cold.InCombat = true;
        cold.DrawnWeapon = s.Ranged ? HandHold.OfCategory((int)WeaponCategory.Bow).Weapon : MeleeDrawn(cold.Fighter!);
        world.SystemOf<AggroSystem>()?.MarkFighting(world, a, t);
    }

    /// <summary>
    /// Updates <paramref name="s"/> for <see cref="ITaskHandler.Start"/>: keeps an identical running fight untouched, cancels and pauses when a
    /// focused fight changes target or mode, or arms <see cref="CombatSlot.DeadTicks"/> when entering from out of combat.
    /// </summary>
    void StartSlot(World world, CharacterCold cold, ref CombatSlot s, int t, int generation, bool picked, int now)
    {
        if (cold.InCombat && s.Picked && picked && s.TaskSlot == t && s.TaskGeneration == generation) return;

        bool replacedFocused = cold.InCombat && (s.Picked || picked);
        if (replacedFocused)
        {
            int dead = DeadTicksOf(in s, now, world.TickSeconds);
            s.ListEpoch++;
            s.AttackTech = -1;
            s.NextBlow = 0;
            s.ReactTech = -1;
            s.ClearHeldBlock();
            s.Engaged = false;
            s.Approaching = false;
            s.AskTick = 0;
            s.LastTech = -1;
            s.PauseUntil = Math.Max(s.PauseUntil, now + dead);
            s.ReadyTick = Math.Max(s.ReadyTick, s.PauseUntil);
        }
        else if (!cold.InCombat)
        {
            s.AskTick = 0;
            if (s.DeadTicks > 0)
            {
                s.PauseUntil = Math.Max(s.PauseUntil, now + s.DeadTicks);
                s.ReadyTick = Math.Max(s.ReadyTick, s.PauseUntil);
                s.DeadTicks = 0;
            }
            else
            {
                s.ReadyTick = now;   // no wait before the first swing (startupState enters the attack at once)
            }
        }

        if (s.TargetSlot != t || s.TargetGeneration != generation)
        {
            s.Engaged = false;
            s.Approaching = false;
            s.LastTech = -1;
        }

        s.TargetSlot = t;
        s.TargetGeneration = generation;
        (s.TaskSlot, s.TaskGeneration) = (t, generation);
        s.Picked = picked;
        s.PickTick = now + PickTicks(world, cold);
    }

    /// <summary>
    /// The fight ends with any other task (a new task drops the fight task) and with the Stop order; nothing for a character not fighting.
    /// </summary>
    void ITaskHandler.End(World world, int slot, CharacterTask task, TaskEnd reason)
    {
        var live = Live(world);
        if (world.Characters.Cold(slot)!.InCombat || slot < live.Length && live[slot].TargetSlot >= 0) Disengage(world, slot);
    }

    /// <summary>
    /// The end of the fight task (<c>Character::endCombatMode</c>, <c>FUN_1406659b0</c> mode 2), from any serial phase: the target, swing and
    /// reaction dropped in both state arrays, remaining dead-time stored, then <see cref="EndFight(CharacterTable, int, long)"/>.
    /// </summary>
    internal void Disengage(World world, CharacterId id)
    {
        if (world.Characters.TryResolveNext(id, out int slot)) Disengage(world, slot);
    }

    /// <summary>
    /// Ends the fights between the characters of human factions <paramref name="a"/> and <paramref name="b"/> (peace made, docs/simulation.md "War and
    /// peace"): each whose target is of the other side is taken out of its fight (<see cref="Disengage(World, int)"/>).
    /// </summary>
    internal void EndFightsBetween(World world, int a, int b)
    {
        var table = world.Characters;
        int count = Math.Min(_read.Length, table.HighWater);
        for (int slot = 0; slot < count; slot++)
        {
            var fought = new CharacterId(_read[slot].TargetSlot, _read[slot].TargetGeneration);
            if (!table.TryResolveKept(fought, out int target) || !table.Next[slot].Alive || SideOf(world, slot) is not { } side
                || SideOf(world, target) is not { } other)
            {
                continue;
            }

            if (side == a && other == b || side == b && other == a) Disengage(world, slot);
        }
    }

    /// <summary>
    /// The human faction of the character in <paramref name="slot"/>, or null.
    /// </summary>
    static int? SideOf(World world, int slot) => world.Players.OfCharacter(world.Characters.Cold(slot))?.Index;

    /// <summary>
    /// Takes the character in <paramref name="slot"/> out of its fight: its target, technique, reaction and blow dropped in both state arrays (its
    /// engaged list ended and its remaining dead-time stored), and its fight task ended.
    /// </summary>
    void Disengage(World world, int slot)
    {
        var table = world.Characters;
        if (slot < _read.Length)
        {
            var cold = table.Cold(slot)!;
            ref readonly var live = ref (_scheduledTick == world.Tick && _swappedTick != world.Tick ? ref _write[slot] : ref _read[slot]);
            bool fighting = cold.InCombat || live.TargetSlot >= 0;
            int dead = fighting ? DeadTicksOf(in live, (int)world.Tick, world.TickSeconds) : live.DeadTicks;
            if (cold.InCombat)
            {
                _read[slot].ListEpoch++;
                _write[slot].ListEpoch++;
            }

            Drop(ref _read[slot], dead);
            Drop(ref _write[slot], dead);
            _indexedTick = -1;
        }

        EndFight(table, slot, world.Tick);

        static void Drop(ref CombatSlot s, int dead)
        {
            s.TargetSlot = -1;
            s.TaskSlot = -1;
            s.AttackTech = -1;
            s.NextBlow = 0;
            s.ReactTech = -1;
            s.ClearHeldBlock();
            s.Engaged = false;
            s.Approaching = false;
            s.AskTick = 0;
            s.Picked = false;
            s.DeadTicks = dead;
        }
    }

    /// <summary>
    /// Takes a character out of its fight when it is in one or still has a target.
    /// </summary>
    void LeaveFight(World world, CharacterId id, bool force = false)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot)) return;

        if (force || table.Cold(slot)!.InCombat || _read[slot].TargetSlot >= 0) Disengage(world, slot);
    }

    /// <summary>
    /// The end of a stagger's <c>Task_Stumble</c> (<c>FUN_140335040</c>, <b>Verified</b>), from any serial phase: the stumble clip is dropped in both
    /// state arrays (the animation fades it out), and the wait for the fighter's next move it set is cut to now.
    /// </summary>
    internal void EndStumble(int slot, int now)
    {
        if (slot >= _read.Length) return;

        Drop(ref _read[slot], now);
        Drop(ref _write[slot], now);

        static void Drop(ref CombatSlot s, int now)
        {
            if (s.StumbleClip < 0 || s.StunUntil <= now) return;

            if (s.ReadyTick == s.StunUntil) s.ReadyTick = now;
            s.StumbleClip = -1;
            s.StunUntil = now;
        }
    }

    /// <summary>
    /// The end of the fight task of <paramref name="slot"/> also zeroes its engaged list (<c>FUN_1406659b0</c> mode 2): everyone who let close in on
    /// it is out of it, by a new <see cref="CombatSlot.ListEpoch"/> the fighters read (<see cref="CombatSlot.JoinedEpoch"/>); they keep their target
    /// and ask again.
    /// </summary>
    static void EndFight(CharacterTable table, int slot, ref CombatSlot s, long tick)
    {
        var cold = table.Cold(slot)!;
        if (cold.InCombat) s.ListEpoch++;

        s.ClearHeldBlock();
        s.TaskSlot = -1;
        EndFight(table, slot, tick);
    }

    /// <summary>
    /// Ends a character's fight task: its combat flags cleared, an NPC without a mind of its own sheathes, the attack task steps to idle, and it is
    /// decided again.
    /// </summary>
    static void EndFight(CharacterTable table, int slot, long tick)
    {
        var cold = table.Cold(slot)!;
        if (cold.InCombat) cold.CombatEndedTick = tick;

        cold.Ordered = false;
        cold.InCombat = false;
        cold.CombatRunning = false;
        cold.RangedCombatMode = false;
        cold.TargetFleeingTime = 0;

        // The fight's end sheathes nothing (docs/game/combat.md "Fight lifecycle and orders", weapon away): the planner puts it away before a goal
        // that needs it away (the AI's UNEQUIP_WEAPON step), a player's character once it stops moving on an order (Act). A character without either
        // (no mind) sheathes now.
        if (!cold.IsPlayer && cold.Ai is null) cold.DrawnWeapon = WeaponKinds.None;

        // the fight's own end: idle, its provenance kept (a follow row's, FollowResume)
        if (table.Next[slot].Task == (byte)CharacterTask.Attack) TaskStart.Step(table, slot, CharacterTask.Idle);

        // the fight task ended: the original's "plan finished" replan (FUN_14050d7d0's vfunc 3): a player character is decided again (a follow row
        // takes up its follow), and an AI's mind chooses afresh at the next tick
        DecisionSystem.Replan(cold);
    }

    #endregion

    #region Tick

    /// <summary>
    /// The serial schedule: the state arrays synced and copied, the bolts flown, the turrets ticked and the attackers indexed.
    /// </summary>
    public void Schedule(World world)
    {
        bool synced = Sync(world.Characters);
        int n = world.Characters.HighWater;
        CopyStates(world, n);
        _zones.Copy(n);
        _scheduledTick = world.Tick;
        _projectiles.Fly(world, this);
        if (_indexedTick != world.Tick || _indexedSize != n || synced) IndexAttackers(world);

        TickTurrets(world);
        StandFromThreat(world);
        ExpireSlots(world);
    }

    /// <summary>
    /// Slots per worker job of <see cref="CopyStates"/>.
    /// </summary>
    const int CopyBlock = 512;

    /// <summary>
    /// Starts this tick's states of the first <paramref name="count"/> slots as the last tick's, on the workers: a state is a few hundred bytes. Notes
    /// with them whose running task is aggressive (<see cref="_aggressiveTask"/>).
    /// </summary>
    void CopyStates(World world, int count)
    {
        var table = world.Characters;
        world.ParallelFor((count + CopyBlock - 1) / CopyBlock, World.ParallelFromJobs, job =>
        {
            int from = job * CopyBlock, end = Math.Min(count, from + CopyBlock);
            Array.Copy(_read, from, _write, from, end - from);
            for (int i = from; i < end; i++) _aggressiveTask[i] = table.Cold(i) is { } c && Ai.TaskAggression.OfTask(c) > 0;
        });
    }

    /// <summary>
    /// Standing up from staying low under an immediate melee threat within 40 (<c>Character::threadedUpdatePeriodic</c> <c>FUN_1405d00b0</c>
    /// reading <c>+0x2b0</c>, <c>FUN_1404378f0</c>, <b>Verified</b>): clears <see cref="MedicalState.StayingLow"/> so <see cref="BeforeAct"/> runs
    /// the posture 1 to 0 get-up (<see cref="BodyEvents.StoodUp"/>). Serial, before <see cref="BeforeAct"/>.
    /// </summary>
    void StandFromThreat(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        const byte mask = (byte)(PostureBits.Incapacitated | PostureBits.StayingLow);
        const byte wanted = (byte)PostureBits.StayingLow;
        foreach (int i in table.MaskSlots(ColdColumn.Posture, mask, wanted))
        {
            if (!next[i].Alive || table.Cold(i) is not { Medical: { StayingLow: true, Incapacitated: false, Crawling: false } medical } cold)
                continue;
            if (!cold.CarriedBy.IsNone || cold.InSomething != global::Meitou.Simulation.Locks.HeldState.None) continue;

            if (ImmediateThreat(world, i)) medical.StayingLow = false;
        }
    }

    /// <summary>
    /// The move step (parallel): each fighter faces its target, or turns only as its swing, defence or stumble has it (<see cref="FaceTechnique"/>),
    /// and, with <see cref="CombatOptions.SelfApproach"/>, walks up to its standing gap through the nav agent unless busy (down, swinging,
    /// defending, stunned or shooting).
    /// </summary>
    public void Move(World world, Partition part)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;
        float dt = world.TickSeconds;
        int now = (int)world.Tick;
        foreach (int i in world.Stepping(part))
        {
            if (next[i].Task != (byte)CharacterTask.Attack) continue;

            ref readonly var s = ref _read[i];
            ref var n = ref next[i];
            if (s.AttackTech >= 0 || s.ReactTech >= 0 || !s.Ranged && now < s.StunUntil)
            {
                FaceTechnique(world, i, ref n);
                if (Settings.SelfApproach) n.Velocity = default;
                continue;
            }

            int t = s.TargetSlot;
            if (t < 0 || t >= prev.Length || !prev[t].Alive || prev[t].Generation != s.TargetGeneration) continue;

            var cold = table.Cold(i)!;
            var from = new Vector2(prev[i].Position.X, prev[i].Position.Z);
            var to = new Vector2(prev[t].Position.X, prev[t].Position.Z);
            var delta = to - from;
            float distance = delta.Length();
            if (distance < 1e-3f) continue;

            var dir = delta / distance;

            // Facing the target would undo a turn toward a waypoint. A walker more than 90 degrees off the waypoint cannot step
            // (MovementSystem.Turn). Leading a runner also leaves the heading to movement, which faces the resolved step.
            if (!Settings.SelfApproach && ((n.Flags & (ushort)MoveFlags.HasPath) != 0 || cold.Steer is { Active: true, LeadSeconds: > 0 }))
                continue;

            n.Yaw = StrictMathF.Atan2(dir.X, dir.Y);
            if (!Settings.SelfApproach) continue;

            // A crossbowman stands while it aims or reloads and walks up only while closing in.
            bool shooting = s.Ranged && s.RangedState != (byte)RangedStates.Closing;
            bool busy = s.Down || now < s.StunUntil || shooting;
            float gap = distance - CombatTuning.Footprint(cold) - CombatTuning.Footprint(table.Cold(t));
            float stand = CombatTuning.StandGap(s.Reach, cold.Fighter?.WeaponLength ?? 0, cold.CombatRunning);
            if (busy || gap <= stand)
            {
                n.Velocity = default;
                continue;
            }

            float speed = n.MaxSpeed > 0 ? n.MaxSpeed : Settings.ApproachSpeed;
            if (!cold.CombatRunning) speed = MathF.Min(speed, CombatTuning.FootworkSpeed);

            // a far character's step covers the ticks since its last (the far cadence)
            float dts = world.StepSeconds(i);
            float step = MathF.Min(speed * dts, gap - stand);

            // Through the nav agent, as root motion: a wall stops the body's circle and it slides along it (docs/game/pathfinding.md "Walls").
            var moved = world.Walkability.Slide(prev[i].Position, dir * step, CombatSteering.Radius(cold));
            float x = prev[i].Position.X + moved.X, z = prev[i].Position.Z + moved.Y;
            if (world.Walkability.IsWalkable(x, z, prev[i].Position.Y))
            {
                n.Position = new Vector3(x, world.Walkability.GroundHeight(x, z, prev[i].Position.Y), z);
                n.Velocity = new Vector3(moved.X / dts, 0, moved.Y / dts);
            }
            else
            {
                n.Velocity = default;
            }
        }
    }

    /// <summary>
    /// The medical context of a hit on the character in <paramref name="slot"/>: its toughness, strength, encumbrance and roll key.
    /// </summary>
    MedicalContext MakeContext(World world, int slot, CharacterCold cold) =>
        new(_constants, _options, cold.Race!)
        {
            Toughness = cold.Stats!.ScaledToughness,
            Strength = cold.Stats[StatsEnumerated.Strength],
            DamageTaken = Bodies.ModifierTable.Apply(cold, Bodies.BodyNumber.DamageTaken, 1),
            EncumbranceFactor = cold.Fighter?.EncumbranceFactor ?? 1,
            Seed = world.Seed,
            CharacterKey = Rng.Key(world.Characters.IdOf(slot)),
            NoProstheticLegKo = world.ProstheticLegKoFix,
            MaxKoSeconds = world.MaxKoSeconds,
            Needs = world.NeedRateFilters.Active ? world : null,
            NeedsOf = world.Characters.IdOf(slot),
        };

    /// <summary>
    /// The serial slow world: the body orders of what the body step saw, the unprovoked attacks' assaults booked again, then the state arrays
    /// swapped.
    /// </summary>
    public void SlowWorld(World world)
    {
        world.Players.Sparring.FinishInterrupted(world, this);
        BodyOrders.Pass(world);
        RepeatAssaults(world);
        (_read, _write) = (_write, _read);
        _zones.Swap();
        _swappedTick = world.Tick;
    }

    /// <summary>
    /// Attack Unprovoked (row 61) books its Assault again on every update of the task (<c>FUN_14033c250</c> runs <c>FUN_140334070</c> each time,
    /// <b>Verified</b>), so the pending crime's timer is refreshed for as long as the attacker fights a victim that stays passive;
    /// <see cref="Assaulted"/> is the booking, with its own gates (the victim fighting, wanted, a bandit).
    /// </summary>
    void RepeatAssaults(World world)
    {
        var table = world.Characters;
        if (Crimes is null) return;

        bool indexed = _indexedTick == world.Tick && _indexedSize == table.HighWater && !_index.SkippedTargets;
        if (indexed)
        {
            for (int k = 0; k < _index.AttackerCount; k++) RepeatAssaultSlot(world, table, _index.AttackerSlot(k));
            return;
        }

        int limit = Math.Min(table.HighWater, _read.Length);
        for (int s = 0; s < limit; s++)
            if (_read[s].TargetSlot >= 0) RepeatAssaultSlot(world, table, s);
    }

    /// <summary>
    /// Re-books an unprovoked focused melee attack for slot <paramref name="s"/> when its fight is still active in <see cref="StateOf"/>.
    /// </summary>
    void RepeatAssaultSlot(World world, CharacterTable table, int s)
    {
        if (!table.Next[s].Alive) return;
        if (table.Cold(s) is not { Running: { Task: CharacterTask.Attack, Row: TaskType.UnprovokedFocusedMeleeAttack } })
            return;

        var fight = StateOf(table.IdOf(s));
        if (fight.TargetSlot < 0 || !table.TryResolveNext(new CharacterId(fight.TargetSlot, fight.TargetGeneration), out int victim)) return;

        Crimes!.Assault(world, s, victim, VictimFighting(table, table.IdOf(victim)));
    }

    #endregion
}
