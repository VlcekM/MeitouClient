using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Perception;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// A character's medical state: body parts, blood, wounds, hunger and the KO timer (docs/game/character-stats.md "Needs", "Blood and bleeding", "Body
/// parts and injuries", "First aid"). It belongs to one character and is stepped with <see cref="Tick"/> in seconds of character time; the world runs
/// characters in parallel, so nothing here touches shared state. Randomness comes from the world's seeded rolls through the
/// <see cref="MedicalContext"/>, with a per-character counter kept in the state.
/// <para>Time (<b>Verified</b>, docs/game/character-stats.md "Time"): <c>dt</c> is the character time, real seconds x game speed (the
/// <c>dt * 0.05</c> factors of the original are kept as written); hunger follows the game clock in hours. The KO timer counts the same
/// seconds.</para> Field names follow the save
/// keys of MEDICAL_STATE (docs/formats/save.md): <see cref="Blood"/> <c>blood</c>, <see cref="Bleeding"/> <c>bleeding</c>, <see cref="Hunger"/>
/// <c>hung</c>, <see cref="Fed"/> <c>fed</c>, <see cref="KoTimer"/> <c>KO</c>.
/// </summary>
public sealed partial class MedicalState
{
    /// <summary>
    /// Hunger starts and tops out here (the UI shows level x 100).
    /// </summary>
    public const float MaxHunger = 3;

    /// <summary>
    /// The bleeding wounds' strengths (blood per second each); they clot over time.
    /// </summary>
    readonly List<float> _wounds = [];
    /// <summary>
    /// The rolls drawn so far from the character's medical stream (hit parts, severed limbs, KO timers).
    /// </summary>
    ulong _rollCounter;

    /// <summary>
    /// A medical state of <paramref name="parts"/>, all whole, put in the part order (<see cref="BodyPartTemplate.PartOrder"/>; parts it does not
    /// tell apart keep the order given); the rest starts at its defaults.
    /// </summary>
    public MedicalState(IEnumerable<HealthPart> parts)
    {
        _parts = [.. parts.OrderBy(p => p.Template, BodyPartTemplate.PartOrder)];
        _changes = PartChanges.Track(_parts);
    }

    /// <summary>
    /// The body parts in the part order (<see cref="BodyPartTemplate.PartOrder"/>).
    /// </summary>
    public IReadOnlyList<HealthPart> Parts => _parts;
    /// <summary>
    /// The body parts behind <see cref="Parts"/> and <see cref="PartSpan"/>.
    /// </summary>
    HealthPart[] _parts;

    /// <summary>
    /// Changes to the current anatomy, or null for a body constructed from already tracked parts.
    /// </summary>
    PartChanges? _changes;

    /// <summary>
    /// <see cref="Parts"/> for the every-tick loops (no enumerator to allocate).
    /// </summary>
    internal ReadOnlySpan<HealthPart> PartSpan => _parts;

    /// <summary>
    /// The table columns this medical state updates while its owner is bound in a <see cref="CharacterTable"/>; null when unbound.
    /// </summary>
    ColdColumns? _columns;

    /// <summary>
    /// The owner's slot in <see cref="_columns"/>.
    /// </summary>
    int _slot;

    /// <summary>
    /// Binds this medical state to <paramref name="columns"/> at <paramref name="slot"/> so posture and dirty columns stay current.
    /// </summary>
    internal void BindColumns(ColdColumns columns, int slot)
    {
        _columns = columns;
        _slot = slot;
        if (_changes is not null) _changes.BoundOwner = this;
        WritePosture();
    }

    /// <summary>
    /// Unbinds this medical state from <paramref name="columns"/>.
    /// </summary>
    internal void UnbindColumns(ColdColumns columns)
    {
        if (!ReferenceEquals(_columns, columns)) return;

        if (_changes is not null && ReferenceEquals(_changes.BoundOwner, this)) _changes.BoundOwner = null;
        _columns = null;
    }

    /// <summary>
    /// Whether this body tracks per-part changes through <see cref="_changes"/> (true for every body with independent parts).
    /// </summary>
    internal bool HasPartTracker => _changes is not null;

    /// <summary>
    /// Whether any collapsible body part is currently down (leg-down, stump/crushed, or arm <see cref="HealthPart.IsDown"/>), for the
    /// <see cref="PostureBits.LimbDown"/> column bit.
    /// </summary>
    internal bool HasAnyLimbDown
    {
        get
        {
            foreach (var p in _parts)
            {
                if (!p.Template.Collapses) continue;
                if (p.IsLeg ? p.LegDown(_legKoPoint) : p.IsDown) return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Refreshes the <see cref="ColdColumn.Posture"/> byte for this slot.
    /// </summary>
    void WritePosture() => _columns?.SetByte(ColdColumn.Posture, _slot, ColdColumns.PostureOf(this));

    /// <summary>
    /// Marks <see cref="ColdColumn.HealthDirty"/> and refreshes <see cref="ColdColumn.Posture"/> when a collapsible part changed.
    /// </summary>
    internal void NotifyPartChanged(bool collapses)
    {
        if (_columns is not { } cols) return;

        cols.SetByte(ColdColumn.HealthDirty, _slot, 1);
        if (collapses) cols.SetByte(ColdColumn.Posture, _slot, ColdColumns.PostureOf(this));
    }

    /// <summary>
    /// Marks <see cref="ColdColumn.StateDirty"/> when a limb's state changed.
    /// </summary>
    internal void NotifyLimbChanged() => _columns?.SetByte(ColdColumn.StateDirty, _slot, 1);

    /// <summary>
    /// Save key <c>blood</c>. Current blood; a character has capacity <see cref="BloodCapacity(RaceData, float, bool, float, float)"/>.
    /// </summary>
    public float Blood
    {
        get;
        set
        {
            if (field.Equals(value)) return;
            field = value;
            _columns?.SetByte(ColdColumn.HealthDirty, _slot, 1);
        }
    }

    /// <summary>
    /// Save key <c>bleeding</c>: the current bleed rate (blood per second of character time), recomputed each tick.
    /// </summary>
    public float Bleeding { get; private set; }

    /// <summary>
    /// Per-tick stump blood-loss sum (original <c>MedicalSystem +0x74</c>, 0 without a bleeding stump): used by <see cref="FirstAidNeeds"/>
    /// instead of the global <c>extra blood loss from bodyparts</c> multiplier (#3753).
    /// </summary>
    public float ExtraBloodLoss { get; private set; }

    /// <summary>
    /// Save key <c>hung</c>: the hunger level 0 to 3 (3 full; 2 and above well fed, below 1 starving).
    /// </summary>
    public float Hunger { get => _hunger; set { _hunger = value; _hungerDrain = 0; } }
    /// <summary>
    /// The value behind <see cref="Hunger"/>.
    /// </summary>
    float _hunger = MaxHunger;
    /// <summary>
    /// Sub-ULP hunger drain carried across ticks when a single tick's drain rounds to zero against <see cref="Hunger"/> (e.g. high
    /// <see cref="BodyOptions.HungerTime"/> while resting). Cleared whenever <see cref="Hunger"/> is written directly or food digests.
    /// </summary>
    float _hungerDrain;
    /// <summary>
    /// The carried sub-ULP hunger drain (<see cref="_hungerDrain"/>) for state hashing (<see cref="BodyHash"/>).
    /// </summary>
    internal float HungerDrain => _hungerDrain;

    /// <summary>
    /// Save key <c>fed</c>: the stomach buffer, food waiting to be digested (<b>Unknown</b> in the save, inferred from the name).
    /// </summary>
    public float Fed { get; set; }

    /// <summary>
    /// Save key <c>KO</c>: game minutes of knock-out left (<b>Unknown</b> in the save, inferred from the name).
    /// </summary>
    public float KoTimer { get; set; }

    /// <summary>
    /// Save key <c>unconcious</c> (sic): knocked out.
    /// </summary>
    public bool Unconscious
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            if (_columns is { } cols)
            {
                cols.SetByte(ColdColumn.Posture, _slot, ColdColumns.PostureOf(this));
                cols.SetByte(ColdColumn.StateDirty, _slot, 1);
            }
        }
    }

    /// <summary>
    /// Save key <c>dead</c>.
    /// </summary>
    public bool Dead
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            WritePosture();
            if (value) _columns?.NoteDeath();
        }
    }

    /// <summary>
    /// What killed the character (<see cref="DeathCause.None"/> while alive).
    /// </summary>
    public DeathCause Cause { get; private set; }

    /// <summary>
    /// Set when the character dies and cleared when its death is reported to the code mods' death observers (<see cref="DeathObservers"/>); never
    /// saved or hashed, so a body loaded dead is never reported.
    /// </summary>
    internal bool DeathUnreported
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            WritePosture();
        }
    }

    /// <summary>
    /// Set when the blow that killed the character has been charged to its striker (<see cref="Combat.CombatSystem.Died"/> then charges nobody);
    /// never saved.
    /// </summary>
    internal bool DeathCharged { get; set; }

    /// <summary>
    /// Set when blood reached 0 or while a limb is freshly cut off (<c>+0x163 bloodlossTrauma</c>, <see cref="HasFreshStump"/>); clears only on a
    /// tick that finds blood below capacity and then above 25 (docs/game/character-stats.md "Blood and KO"). While set, a conscious character goes
    /// down only under -25, and the HUD's Toughness XP shows "Blood loss trauma: +2x".
    /// </summary>
    public bool BloodKo { get; private set; }

    /// <summary>
    /// Save key <c>coma</c> (medical <c>+0x162</c>, "Recovery coma"): set when a vital part fell under the KO point, cleared once no vital part is
    /// under 0 (<see cref="VitalPartsKeepDown"/>).
    /// </summary>
    public bool Coma { get; private set; }

    /// <summary>
    /// Knocked out or dead. Also written as save key <c>incapacitated</c>, which in the original is medical <c>+0x160</c> (a leg-collapse part down,
    /// <b>Observed</b>; not matched).
    /// </summary>
    public bool Incapacitated => Unconscious || Dead;

    /// <summary>
    /// The KO point (<see cref="KoPoint"/>) the legs' collapse test uses, from the owner's toughness at the last <see cref="Tick"/> (0 before the
    /// first). Derived, not saved: the first tick after a load sets it again.
    /// </summary>
    public float LegKoPoint
    {
        get => _legKoPoint;
        private set
        {
            bool changed = !_legKoKnown || _legKoPoint != value;
            _legKoPoint = value;
            _legKoKnown = true;
            if (changed) WritePosture();
        }
    }
    /// <summary>
    /// The value behind <see cref="LegKoPoint"/>.
    /// </summary>
    float _legKoPoint;
    /// <summary>
    /// Whether <see cref="LegKoPoint"/> has been set since the state was made or loaded.
    /// </summary>
    bool _legKoKnown;

    /// <summary>
    /// The injuries make an NPC medic pass the patient by, and count it crippled in the target score (<c>FUN_140644170</c>, <b>Verified</b>): a stump
    /// on a leg, or on both arms.
    /// </summary>
    public bool Maimed
    {
        get
        {
            int arms = 0;
            foreach (var p in Parts)
            {
                if (p.Limb != LimbState.Stump) continue;
                if (p.Template.Type == BodyPartType.Leg) return true;
                if (p.Template.Type == BodyPartType.Arm) arms++;
            }
            return arms >= 2;
        }
    }

    /// <summary>
    /// Whether any leg part is amputated or crushed (no prosthetic fitted): such a character leaves a bed only on an order (#3692, #4313).
    /// </summary>
    public bool MissingLeg
    {
        get
        {
            foreach (var p in Parts)
                if (p.IsLeg && p.Limb is LimbState.Stump or LimbState.Crushed) return true;

            return false;
        }
    }

    /// <summary>
    /// The original's forced crawl (posture 2, <c>FUN_140649320</c>, <b>Observed</b>): a conscious character with a stats object (not an animal) any
    /// of whose legs is down by <see cref="HealthPart.LegDown"/>. One leg is enough; it moves at <see cref="Speed.CrawlSpeed"/> and plays the
    /// grounded clips. Read live, so a hit shows at once.
    /// </summary>
    public bool Crawling
    {
        get
        {
            // The original's flag (medical +0x160) is only set by the medical tick: before the first one (KO point not yet known) nobody is crippled,
            // where a KO point of 0 would ground anyone with a leg merely below 0 (between 0 and the KO point a leg only limps).
            return !Incapacitated && LegsDown;
        }
    }

    /// <summary>
    /// The last <see cref="LegsDown"/> answer in one word, so the looks of several threads read and write it without a lock: the KO point's bits
    /// (high half), the part version (its low 31 bits) and the answer (bit 0); <see cref="LegsDownUnknown"/> for none.
    /// </summary>
    long _legsDownCache = LegsDownUnknown;
    /// <summary>
    /// No cached <see cref="LegsDown"/>: the KO point's half is a NaN no KO point has.
    /// </summary>
    const long LegsDownUnknown = -1;

    /// <summary>
    /// Cached <see cref="PartVersion"/> when every part was verified pristine (full flesh, zero stun/bandage/rig/wear, original limb),
    /// paired with the minimum flesh across all parts so <see cref="Tick"/> can skip per-part loops and <see cref="LegsDown"/> locking.
    /// </summary>
    (int Version, bool Pristine, float MinFlesh) _pristineCache;

    /// <summary>
    /// Whether <see cref="_pristineCache"/> has been populated for the current anatomy.
    /// </summary>
    bool _pristineKnown;

    /// <summary>
    /// Cached part-only base aid need of <see cref="FirstAidNeeds"/>, valid while <see cref="_aidBaseKnown"/> and the part version and race match.
    /// </summary>
    (int Version, RaceData? Race, float Organic, float Robot) _aidBaseCache;
    /// <summary>
    /// Whether <see cref="_aidBaseCache"/> holds a valid entry.
    /// </summary>
    bool _aidBaseKnown;

    /// <summary>
    /// Whether every part is currently pristine (at or above full HP, zero stun/bandage/rig/wear, normal hit focus, original limb, never down) and
    /// strictly above <paramref name="koPoint"/>, cached against <see cref="PartVersion"/>.
    /// </summary>
    bool PartsPristineAbove(float koPoint)
    {
        int version = PartVersion();
        if (!_pristineKnown || _pristineCache.Version != version)
        {
            bool pristine = true;
            float minFlesh = float.PositiveInfinity;
            for (int i = 0; i < _parts.Length; i++)
            {
                var p = _parts[i];
                float m = MathF.Max(p.MaxHp, 0.01f);
                if (p.Flesh < m || p.Stun > 0 || p.Bandage > 0 || p.Rig > 0 || p.Wear > 0 || p.Limb != LimbState.Original)
                {
                    pristine = false;
                    minFlesh = 0;
                    break;
                }

                if (p.Flesh < minFlesh) minFlesh = p.Flesh;
            }

            _pristineCache = (version, pristine, minFlesh);
            _pristineKnown = true;
        }

        return _pristineCache.Pristine && koPoint < _pristineCache.MinFlesh && !AnyPartFocusedOrDown();
    }

    /// <summary>
    /// Whether a part's hit focus is raised or it went down: both are set without bumping <see cref="HealthPart.Version"/>, so they are read live
    /// rather than cached in <see cref="_pristineCache"/>.
    /// </summary>
    bool AnyPartFocusedOrDown()
    {
        foreach (var p in _parts)
        {
            if (p.HitMult > 1 || p.WasDown) return true;
        }

        return false;
    }

    /// <summary>
    /// Cache stamp for the current anatomy, including changes made directly through <see cref="Parts"/>.
    /// </summary>
    int PartVersion()
    {
        if (_changes is { } changes) return changes.Version;

        int version = 0;
        foreach (var p in _parts) version += p.Version;

        return version;
    }

    /// <summary>
    /// A leg is down by <see cref="HealthPart.LegDown"/> whether or not the character is conscious (the original's flag +0x160 is set by the tick
    /// either way); needs the KO point known.
    /// </summary>
    bool LegsDown
    {
        get
        {
            if (!HasStatsObject || !_legKoKnown) return false;

            float ko = LegKoPoint;
            long key = (long)BitConverter.SingleToInt32Bits(ko) << 32 | (uint)PartVersion() << 1;
            long cached = Volatile.Read(ref _legsDownCache);
            if ((cached & ~1L) == key) return (cached & 1) != 0;

            bool down = AnyLegDown(ko);
            Volatile.Write(ref _legsDownCache, down ? key | 1 : key);
            return down;
        }
    }

    /// <summary>
    /// Whether any leg is down at the KO point <paramref name="ko"/> (<see cref="HealthPart.LegDown"/>), from the parts themselves.
    /// </summary>
    bool AnyLegDown(float ko)
    {
        foreach (var p in _parts)
            if (p.IsLeg && p.LegDown(ko)) return true;

        return false;
    }

    /// <summary>
    /// Set by <see cref="Tick"/> on the update that finds a leg down where the last one did not (the original's first set of the crippled flag, which
    /// calls <c>FUN_1405c8330</c>: the character stops and its orders and tasks are cleared, docs/game/ragdolls.md "Forced crawl");
    /// <see cref="BodySystem"/> takes it in a serial phase. The first tick after a load only learns the state. Not saved.
    /// </summary>
    public bool CollapseOnset { get; set; }
    /// <summary>
    /// Whether a leg was down at the last tick (1 yes, 0 no, -1 not known yet: the first tick after a load only learns it).
    /// </summary>
    int _legsWereDown = -1;

    /// <summary>
    /// The planner's <c>myLegsAreMessedUp</c> (state 103, <c>FUN_1409980c0</c>, docs/game/ai-tasks.md "Planner states"): false when a leg is a stump
    /// (the limb-state table's legs, <c>FUN_14002a6e9</c>); else true when a leg is down by <see cref="HealthPart.LegDown"/> (<c>FUN_140644450</c>)
    /// and the KO point is under its maximum health less its stun, i.e. the leg could still be fixed. The original names its two leg parts
    /// (<c>+0x4d8</c>, <c>+0x4e0</c>); here they are the parts with a leg <c>collapse part</c>. Like <see cref="Crawling"/> it needs the KO point
    /// known.
    /// </summary>
    public bool LegsMessedUp
    {
        get
        {
            if (!_legKoKnown) return false;
            foreach (var p in _parts) if (p.IsLeg && p.Limb == LimbState.Stump) return false;
            foreach (var p in _parts) if (p.IsLeg && p.LegDown(LegKoPoint) && LegKoPoint < p.MaxHp - p.Stun) return true;
            return false;
        }
    }

    /// <summary>
    /// Posture 0 (<c>PS_NORMAL</c>, docs/game/ragdolls.md "Forced crawl"): conscious, neither staying low nor crawling, read live. A leg going down
    /// at posture 0 knocks the character out (<see cref="LegCollapse"/>, which reads the posture as of the last tick).
    /// </summary>
    public bool Standing => !Unconscious && !StayingLow && !Crawling;

    /// <summary>
    /// The voluntary crawl (posture 1 <c>PS_STAYING_LOW</c>, docs/game/ragdolls.md "Staying low"): set on waking while sneaking, cleared by a speed
    /// order, sneak off, Stand Up or a melee attack. Kept on the medical state beside <see cref="Crawling"/> so <see cref="Prone"/> reads both; not
    /// saved (the original's save key, if any, is <b>Unknown</b>).
    /// </summary>
    public bool StayingLow
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            WritePosture();
        }
    }

    /// <summary>
    /// Playing dead (posture 3 <c>PS_PLAYING_DEAD</c>, docs/game/ragdolls.md "Playing dead"): the knockout is over but the character lies on, still
    /// <see cref="Unconscious"/> to everyone, until it is safe to get up (<see cref="MedicalContext.PlayDead"/>) or <see cref="StandUp"/>. Not saved:
    /// after a load the next tick decides again.
    /// </summary>
    public bool PlayingDead { get; private set; }

    /// <summary>
    /// Out cold and not playing dead (<c>Character::isLiterallyUnconciousNotPretending</c>, <c>FUN_1405c9df0</c>, which also counts the dead).
    /// </summary>
    internal bool OutCold => Unconscious && !PlayingDead;

    /// <summary>
    /// The knockout is over (the original's knocked-out byte, medical <c>+0x161</c>, is clear) but the character still lies as knocked out, still
    /// <see cref="Unconscious"/> to everyone: the knockout ends on the character's periodic turn (or a treatment's, a bite's or the rack's collapse
    /// reassessment) and it gets up on its next periodic turn (docs/game/ragdolls.md "Staying low"); playing dead keeps it. The top speed is
    /// recomputed from here on (<see cref="TopSpeedDelay"/>). Not saved: a character loaded in this window ends its knockout again on its next turn.
    /// </summary>
    public bool KnockoutOver { get; private set; }

    /// <summary>
    /// The knocked-out byte (medical <c>+0x161</c>): <see cref="Unconscious"/> with the knockout not yet over (<see cref="KnockoutOver"/>).
    /// </summary>
    internal bool KnockedOut => Unconscious && !KnockoutOver;

    /// <summary>
    /// The crippled flag the run speed reads (medical <c>+0x160</c>, <c>FUN_140886460</c>): <see cref="Crawling"/>, or a leg down once the knockout
    /// is over (<see cref="KnockoutOver"/>), so the top speed recomputed then is already the crawl's when the character gets up.
    /// </summary>
    internal bool Crippled => Crawling || KnockoutOver && !Dead && LegsDown;

    /// <summary>
    /// Knocked out with nothing but the KO timer keeping it down (vital parts and blood allow waking): whether it may wake within
    /// <paramref name="dt"/> seconds. Read-only: never mutates <see cref="Coma"/>.
    /// </summary>
    public bool WakesWithin(float dt) => Unconscious && !Dead && KoTimer <= dt && !VitalPartsWouldKeepDown() && Blood >= WakeBloodFloor;

    /// <summary>
    /// An arm or leg stump whose h - s is still under -M (M of the stump's base HP 5), as right after the cut (<c>hasFreshlySeveredALimb</c>
    /// <c>FUN_140645350</c>, <b>Verified</b> decompile). While one is, each tick sets <see cref="BloodKo"/> and blood holds an unconscious character
    /// down only under -25, as a conscious one.
    /// </summary>
    public bool HasFreshStump
    {
        get
        {
            foreach (var p in _parts)
                if (p.Limb == LimbState.Stump && p.Template.Type is BodyPartType.Leg or BodyPartType.Arm && p.Flesh - p.Stun < -p.MaxHp) return true;
            return false;
        }
    }

    /// <summary>
    /// The blood an unconscious character needs to wake: 0, or -25 with a <see cref="HasFreshStump"/> (<c>reassessCollapseMode</c> then takes the
    /// conscious rule).
    /// </summary>
    float WakeBloodFloor => HasFreshStump ? -25 : 0;

    /// <summary>
    /// The blood under which a conscious character is knocked out (<c>CheckBlood</c>): 0, or -25 once <see cref="BloodKo"/> is set.
    /// </summary>
    public float BloodKoBelow => BloodKo ? -25 : 0;

    /// <summary>
    /// The blood under which the character is out now (the medical panel's Blood line): <see cref="BloodKoBelow"/> while conscious, the blood an
    /// unconscious one needs to wake (<see cref="WakeBloodFloor"/>) while out.
    /// </summary>
    public float BloodDownBelow => Unconscious ? WakeBloodFloor : BloodKoBelow;

    /// <summary>
    /// How <see cref="StandUp"/> ended playing dead (staying low or not) for the get-up to take, instead of the sneak order; null when it did not.
    /// </summary>
    public bool? WokenLow { get; set; }

    /// <summary>
    /// A wake requested mid-tick by being eaten (<c>Character +0xec</c> <c>playerWantsMeToGetUp</c>, <c>FUN_140650370</c>), carrying whether the
    /// victim was sneaking; null when none is pending. Consumed on the next tick's <see cref="BodySystem"/> step so <see cref="Unconscious"/> clears
    /// before combat, animation, captives and ragdolls rather than mid-<c>SlowWorld</c>. Not saved.
    /// </summary>
    internal bool? PendingStandUp { get; private set; }

    /// <summary>
    /// Queues <c>playerWantsMeToGetUp</c> for the next tick's body step (<see cref="PendingStandUp"/>); ignored when dead or already awake.
    /// </summary>
    internal void RequestStandUp(bool stayLow = false)
    {
        if (Dead || !Unconscious) return;

        PendingStandUp = stayLow;
    }

    /// <summary>
    /// Takes and clears <see cref="PendingStandUp"/>; true when a wake was requested, with <paramref name="stayLow"/> set to its sneak flag.
    /// </summary>
    internal bool TakePendingStandUp(out bool stayLow)
    {
        if (PendingStandUp is not { } low)
        {
            stayLow = false;
            return false;
        }

        stayLow = low;
        PendingStandUp = null;
        return true;
    }

    /// <summary>
    /// Posture 0 (or 1 with <paramref name="stayLow"/>): ends staying low, and playing dead at once.
    /// </summary>
    public void StandUp(bool stayLow = false)
    {
        StayingLow = stayLow;
        PendingStandUp = null;
        if (!PlayingDead) return;
        PlayingDead = false;
        KnockoutOver = false;
        Unconscious = false;
        KoTimer = 0;
        WokenLow = stayLow;
    }

    /// <summary>
    /// Posture not 0 while conscious: <see cref="Crawling"/> or <see cref="StayingLow"/>. What the grounded clips, the prone techniques and the
    /// stealth x2 read.
    /// </summary>
    public bool Prone => !Incapacitated && HasStatsObject && (StayingLow || Crawling);

    /// <summary>
    /// The character's light level P that the stat multiplier's light term reads (<c>FUN_1406457e0</c> reads Character <c>+0xd8</c>, the light level
    /// of docs/game/perception.md "Sight", <b>Verified</b>): 1 in daylight, 0 in the dark. <see cref="BodySystem"/> copies it from
    /// <see cref="SightMap.Light"/> every tick; derived, not saved.
    /// </summary>
    public float Light { get; set; } = 1;

    /// <summary>
    /// The untreated wounds' strengths, in creation order.
    /// </summary>
    public IReadOnlyList<float> Wounds => _wounds;

    /// <summary>
    /// Game minutes left of the starvation limiter (<c>isHungerKO</c> <c>FUN_140644320</c>'s stamp <c>+0x150</c> and length <c>+0x158</c>, as a
    /// countdown): a starvation pulse above <see cref="StarvedBelow"/> fires only once it has run out, and re-arms it. Not saved, as in the original
    /// (its constructor zeroes both), so the first test after a load may pass.
    /// </summary>
    float _starveLimiter;

    #region Creation

    /// <summary>
    /// A healthy new character: every part at its maximum, full blood, hunger 3. <paramref name="strength"/> sets the blood capacity.
    /// </summary>
    public static MedicalState Create(RaceData race, float strength, bool hasStats = true, float hpMultiplier = 1, float bodyScale = 1)
    {
        // The constructor puts them in the part order; parts it does not tell apart keep the race's order.
        var parts = race.Anatomy.Select(a =>
        {
            var p = new HealthPart(a.Part, a.HitWeight, a.BaseHp)
            {
                HpMultiplier = hpMultiplier,
                BodyScale = bodyScale,
                SelfHealing = race.SelfHealing,
            };
            p.Flesh = p.MaxHp;
            return p;
        });
        var state = new MedicalState(parts) { HasStatsObject = hasStats, ScaleK = hpMultiplier, ScaleZ = bodyScale };
        state.Blood = BloodCapacity(race, strength, hasStats, hpMultiplier, bodyScale);
        return state;
    }

    /// <summary>
    /// Rebuilds the body parts on this existing <see cref="MedicalState"/> for <paramref name="race"/> (matching the original's
    /// <c>Character::setRace</c>), carrying stumps, crushed limbs and fitted prosthetics (with their damage/wear/stun) from the previous parts
    /// while keeping blood, hunger, knockout and all other medical fields intact.
    /// </summary>
    internal void SetRaceParts(RaceData race)
    {
        HealthPart[] previous = _parts;
        var next = race.Anatomy.Select(a =>
        {
            var p = new HealthPart(a.Part, a.HitWeight, a.BaseHp)
            {
                HpMultiplier = ScaleK,
                BodyScale = ScaleZ,
                SelfHealing = race.SelfHealing,
            };
            p.Flesh = p.MaxHp;
            return p;
        }).OrderBy(p => p.Template, BodyPartTemplate.PartOrder).ToArray();

        _parts = next;
        if (_changes is not null && ReferenceEquals(_changes.BoundOwner, this)) _changes.BoundOwner = null;
        _changes = PartChanges.Track(next);
        if (_columns is not null && _changes is not null) _changes.BoundOwner = this;
        CarryLimbs(previous, this);
        if (_columns is { } cols)
        {
            cols.SetByte(ColdColumn.HealthDirty, _slot, 1);
            cols.SetByte(ColdColumn.StateDirty, _slot, 1);
            WritePosture();
        }
        _pristineKnown = false;   // the new anatomy's tracker counts from 0 again, so its version may match the old cache's

        lock (_summaryLock)
        {
            _summaryKnown = false;
            _aidBaseKnown = false;
        }

        Volatile.Write(ref _legsDownCache, LegsDownUnknown);
    }

    /// <summary>
    /// Puts the old body's limbs onto <paramref name="medical"/>'s rebuilt parts (<c>FUN_14064dd10</c>): stumps and crushed limbs stay so
    /// and are as healthy as the other new parts (the limb table setter <c>FUN_1400cfdd0</c> writes no flesh), so an untreated stump does not bleed
    /// on the new body; fitted prosthetics keep their item, damage, wear and stun.
    /// </summary>
    internal static void CarryLimbs(ReadOnlySpan<HealthPart> previous, MedicalState medical)
    {
        for (int k = 0; k < 4; k++)
        {
            HealthPart? old = null;
            foreach (var p in previous)
            {
                if (p.Template.LimbSlot == k) { old = p; break; }
            }

            if (old is null || medical.LimbPart(k) is not { } part) continue;

            if (old is { Limb: LimbState.Replaced, Replacement: { } limb })
            {
                medical.FitReplacement(limb, old.ReplacementItem);
                part.Wear = old.Wear;
                part.Stun = old.Stun;
                part.Bandage = old.Bandage;
                part.Rig = old.Rig;
                part.Flesh = MathF.Min(old.Flesh, part.MaxHp);
            }
            else if (old.Limb is LimbState.Stump or LimbState.Crushed)
            {
                part.Limb = old.Limb;
                if (old.Limb == LimbState.Stump) part.Flesh = part.MaxHp;
            }

            part.WasDown = part.IsDown;
        }
    }

    /// <summary>
    /// False for an animal: the character's slot 0x250 (the humanoid stats object) is null for a <c>CharacterAnimal</c> (<b>Observed</b>,
    /// docs/game/animals.md), so the blood capacity takes s = 1 and the hit path cannot sever limbs. Set at creation; ANDed with
    /// <see cref="MedicalContext.HasStats"/>.
    /// </summary>
    public bool HasStatsObject { get; private set; } = true;

    /// <summary>
    /// The character's slot-0x390 factor k (1 for humans; an animal's size, lerp(age, scale min, scale max)): the parts' HP multiplier, the blood
    /// capacity and the hunger rate.
    /// </summary>
    public float ScaleK { get; private set; } = 1;

    /// <summary>
    /// The character's slot-0x238 factor z (1 for humans; an animal's <c>HP mult</c>): the parts' body scale and the blood capacity.
    /// </summary>
    public float ScaleZ { get; private set; } = 1;

    /// <summary>
    /// Makes this an animal's body (docs/game/animals.md "Body"): no humanoid stats object, size <paramref name="size"/> (slot 0x390) as the parts'
    /// HP multiplier and <paramref name="hpMult"/> (slot 0x238) as their body scale. A save holds neither, so a loaded animal gets them here; the
    /// ageing calls it with the new size every tick, as the original reads slot 0x390 into the parts' multiplier every tick. A part whose multiplier
    /// is the size last set takes the new size as it is; one a code mod has changed (Limb Toughness's bonus) keeps its factor on the size, so the
    /// medical tick of a growing animal heals to the maximum the mod set, not to the plain one.
    /// </summary>
    public void SetAnimalBody(float size, float hpMult)
    {
        float before = ScaleK;
        (HasStatsObject, ScaleK, ScaleZ) = (false, size, hpMult);
        foreach (var p in _parts) (p.HpMultiplier, p.BodyScale) = (GrownMultiplier(p.HpMultiplier, before, size), hpMult);
    }

    /// <summary>
    /// A part's multiplier <paramref name="current"/> after the size went from <paramref name="before"/> to <paramref name="size"/>: the size itself
    /// for a part still at the old size (so a body no code touched gets exactly the size), else carried along with it.
    /// </summary>
    static float GrownMultiplier(float current, float before, float size) =>
        current == before || before <= 0 || !float.IsFinite(current) ? size : current * (size / before);

    /// <summary>
    /// This character's blood capacity under <paramref name="ctx"/> (its stats object and scale factors applied).
    /// </summary>
    public float Capacity(in MedicalContext ctx) => BloodCapacity(ctx.Race, ctx.Strength, ctx.HasStats && HasStatsObject, ScaleK, ScaleZ);

    /// <summary>
    /// The blood capacity (<c>FUN_1406440a0</c>): <c>min blood</c> + (<c>max blood</c> - <c>min blood</c>) x s x k x z, s = strength / 100 for a
    /// character with a stats object (1 otherwise), k and z the two scale slots (1.0 for humans). So a human holds 75 at strength 0 and 150 at 100;
    /// not clamped, so 0 at strength -100 (<b>Verified</b>, disassembly).
    /// </summary>
    public static float BloodCapacity(RaceData race, float strength, bool hasStats = true, float k = 1, float z = 1) =>
        race.MinBlood + (race.MaxBlood - race.MinBlood) * (hasStats ? strength / 100 : 1) * k * z;

    #endregion

    #region Queries

    /// <summary>
    /// The hunger under which <see cref="ReallyHungry"/> holds (<c>DAT_14168ba14</c>, <b>Verified</b> bytes: 1.25).
    /// </summary>
    public const float ReallyHungryBelow = 1.25f;

    /// <summary>
    /// The hunger under which starvation keeps a character down whatever its refractory period (<c>MedicalSystem::isHungerKO</c>
    /// <c>FUN_140644320</c>'s first test, <c>DAT_14167fad0</c>, <b>Verified</b> bytes: 0.1).
    /// </summary>
    public const float StarvedBelow = 0.1f;

    /// <summary>
    /// The hunger under which the stat multiplier's hunger term drops below 1 (<see cref="Bodies.StatMultiplier"/>: lerp(h0, 1, clamp(hunger - 1,
    /// 0, 1)), <c>FUN_1406457e0</c>, <b>Verified</b>): the stat penalty starts here.
    /// </summary>
    public const float StatPenaltyBelow = 2;

    /// <summary>
    /// Whether an arm works (the medical object's arm bytes, set every tick by <c>FUN_140649320</c> through <c>FUN_140644450</c>, <b>Verified</b>
    /// disassembly <c>0x140644472</c>; docs/game/combat.md "Arms"): no part whose <c>collapse part</c> has the arm's bit (4 left, 2 right) is a stump
    /// or crushed, has flesh - stun &lt; -<see cref="HealthPart.StoredMaxHp"/>, or collapses and is down (flesh - stun + rig &lt; 0). A fitted
    /// prosthetic works.
    /// </summary>
    public bool ArmWorks(bool left)
    {
        int bit = left ? 4 : 2;
        foreach (var p in _parts)
        {
            if ((p.Template.CollapsePart & bit) == 0) continue;
            if (p.Limb is LimbState.Stump or LimbState.Crushed) return false;
            if (p.Flesh - p.Stun < -p.StoredMaxHp) return false;
            if (p.Template.Collapses && p.IsDown) return false;
        }
        return true;
    }

    /// <summary>
    /// Both arms work (<see cref="ArmWorks"/>): the planner's <c>hasTwoWorkingArm</c>, which a crossbow, a heavy weapon or a polearm needs.
    /// </summary>
    public bool BothArmsWork => ArmWorks(left: true) && ArmWorks(left: false);

    /// <summary>
    /// The aggregates of <c>FUN_140644e60</c>; <paramref name="exemptFromWear"/> gives the arm aggregate 1.0 and working arms (animals, slot-0x248,
    /// <c>FUN_140644450</c>).
    /// </summary>
    public BodyAggregates Aggregates(bool exemptFromWear = false) =>
        exemptFromWear ? Summary.Aggregates with { Arm = 1, LeftArmDisabled = false, RightArmDisabled = false } : Summary.Aggregates;

    /// <summary>
    /// The lowest part fraction (1 for a body without parts), the way <c>Enumerable.Min</c> reads floats: a NaN wins.
    /// </summary>
    public float WorstPart => Summary.Worst;

    /// <summary>
    /// The blood the first 8 parts show, a byte each (<see cref="BloodAmounts(MedicalState)"/>).
    /// </summary>
    public ulong ShownBlood => Summary.Blood;

    /// <summary>
    /// The part figures, kept while no part changed. A value under a lock: the
    /// publish reads it from several threads, and a new record on every change (a bleeding or healing character's every tick) was garbage.
    /// </summary>
    internal readonly record struct PartSummary(int Version, BodyAggregates Aggregates, float Worst, ulong Blood);
    /// <summary>
    /// The part figures last computed; valid while <see cref="_summaryKnown"/> and its version matches <see cref="PartVersion"/>.
    /// </summary>
    PartSummary _summary;
    /// <summary>
    /// Whether <see cref="_summary"/> has been computed.
    /// </summary>
    bool _summaryKnown;
    /// <summary>
    /// Guards <see cref="_summary"/>: the publish reads it from several threads.
    /// </summary>
    readonly Lock _summaryLock = new();

    /// <summary>
    /// The part figures for the parts as they are now, computed again only when a part's version moved.
    /// </summary>
    internal PartSummary Summary
    {
        get
        {
            int version = PartVersion();
            lock (_summaryLock)
            {
                if (_summaryKnown && _summary.Version == version) return _summary;
                _summary = new(version, ComputeAggregates(), ComputeWorstPart(), BloodAmounts(this));
                _summaryKnown = true;
                return _summary;
            }
        }
    }

    /// <summary>
    /// The lowest health fraction of the parts (1 with none); NaN when a part's is NaN.
    /// </summary>
    float ComputeWorstPart()
    {
        if (_parts.Length == 0) return 1;
        float worst = _parts[0].Fraction;
        if (float.IsNaN(worst)) return worst;
        for (int k = 1; k < _parts.Length; k++)
        {
            float f = _parts[k].Fraction;
            if (f < worst) worst = f;
            else if (float.IsNaN(f)) return f;
        }
        return worst;
    }

    /// <summary>
    /// The parts' figures for the stat multipliers (<c>FUN_140644e60</c>, <c>FUN_140649320</c>): the best arm (unclamped, floored at -1), the head
    /// (unclamped; 1 when the race has none), the worst torso part (unclamped; 1 when there is none), and which arms are disabled (including stumps
    /// and crushed limbs via <see cref="ArmWorks"/>).
    /// </summary>
    BodyAggregates ComputeAggregates()
    {
        float arm = -1, head = 1, torso = 100;
        bool anyArm = false, anyTorso = false;
        foreach (var p in _parts)
        {
            float f = p.Fraction;
            switch (p.Template.Type)
            {
                case BodyPartType.Arm:
                    anyArm = true;
                    if (f > arm) arm = f;
                    break;
                case BodyPartType.Head:
                    head = f;
                    break;
                case BodyPartType.Torso:
                    anyTorso = true;
                    if (f < torso) torso = f;
                    break;
            }
        }

        return new BodyAggregates(!anyArm ? 1 : arm, head, anyTorso ? torso : 1, !ArmWorks(left: true), !ArmWorks(left: false));
    }

    /// <summary>
    /// The stat multiplier in [0, 1] (<c>FUN_1406457e0</c>); see <see cref="StatMultiplier"/>.
    /// </summary>
    public float StatMultiplier(StatsEnumerated stat,
        StatUse use = StatUse.Hunger | StatUse.Limbs | StatUse.Light | StatUse.DamageState | StatUse.Stun,
        StatFactors? factors = null, bool exemptFromWear = false) =>
        Bodies.StatMultiplier.Compute(this, stat, use, factors ?? (StatFactors.None with { Stun = DustStatFactor }),
            Aggregates(exemptFromWear), Light);

    /// <summary>
    /// The body term of stealth (<c>FUN_140644da0</c>, medical <c>+0xb4</c>): the lowest health fraction over the torso and leg parts (1 with none)
    /// plus <paramref name="toughness"/> x 0.01, clamped to [0, 1]. Stealth has no hunger or arm term (docs/game/character-stats.md "Effective
    /// stealth").
    /// </summary>
    public float StealthBodyFactor(float toughness)
    {
        float f = 1;
        foreach (var p in _parts)
            if (p.Template.Type is BodyPartType.Torso or BodyPartType.Leg) f = MathF.Min(f, p.Fraction);
        return Math.Clamp(f + toughness * 0.01f, 0, 1);
    }

    /// <summary>
    /// The product of the fitted arm prosthetics' multipliers for a stat (1 with none).
    /// </summary>
    public float ArmItemFactor(StatsEnumerated stat) => ItemFactor(stat, legs: false);

    /// <summary>
    /// The product of the fitted leg prosthetics' multipliers for a stat (1 with none).
    /// </summary>
    public float LegItemFactor(StatsEnumerated stat) => ItemFactor(stat, legs: true);

    /// <summary>
    /// A prosthetic is fitted to an arm or a leg (<c>FUN_140883690</c>: one of the four limb slots holds an item).
    /// </summary>
    public bool HasProsthetics
    {
        get
        {
            foreach (var p in _parts)
                if (p.Limb == LimbState.Replaced && p.Replacement is not null && p.Template.Type is BodyPartType.Arm or BodyPartType.Leg) return true;
            return false;
        }
    }

    /// <summary>
    /// The sum of the fitted prosthetics' <c>unarmed damage bonus</c> (<see cref="LimbReplacement.UnarmedDamageBonus"/>, truncated to an int as the
    /// original stores and displays it) across arms and legs.
    /// </summary>
    public int UnarmedDamageBonus
    {
        get
        {
            int bonus = 0;
            foreach (var p in _parts)
            {
                if (p.Limb == LimbState.Replaced && p.Replacement is { } r && p.Template.Type is BodyPartType.Arm or BodyPartType.Leg)
                    bonus += r.UnarmedDamageBonus(p.ReplacementQuality);
            }
            return bonus;
        }
    }

    /// <summary>
    /// The product of the fitted prosthetics' multipliers for <paramref name="stat"/>, over the legs or over the arms.
    /// </summary>
    float ItemFactor(StatsEnumerated stat, bool legs)
    {
        float f = 1;
        foreach (var p in _parts)
        {
            bool isLeg = p.Template.Type == BodyPartType.Leg;
            bool isArm = p.Template.Type == BodyPartType.Arm;
            if (p.Limb == LimbState.Replaced && p.Replacement is { } r && (legs ? isLeg : isArm))
                f *= r.Multiplier(stat, p.ReplacementQuality);
        }
        return f;
    }

    /// <summary>
    /// Read-only check matching <see cref="VitalPartsKeepDown"/> without mutating <see cref="Coma"/>: when <see cref="_legKoKnown"/> is false
    /// (before the first <see cref="Tick"/> after a load), only an already-set <see cref="Coma"/> with a vital part under 0 counts, rather than
    /// treating the uninitialized 0 <see cref="LegKoPoint"/> as a 0 HP coma threshold.
    /// </summary>
    bool VitalPartsWouldKeepDown()
    {
        foreach (var p in _parts)
        {
            if (!p.IsVital) continue;
            float v = p.Flesh - p.Stun + p.Rig;
            if (_legKoKnown && v < _legKoPoint || Coma && v < 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a vital part keeps the character out (<c>reassessCollapseMode</c> through <c>getCollapseStage</c>, docs/game/character-stats.md "Blood
    /// and KO"): a vital part with h - s + extra under <paramref name="koPoint"/> sets <see cref="Coma"/>; while it is set any vital part under 0
    /// keeps the character out, and it clears once none does. A vital part between the KO point and 0 does not keep a character out without it.
    /// </summary>
    bool VitalPartsKeepDown(float koPoint)
    {
        bool down = false;
        foreach (var p in _parts)
        {
            if (!p.IsVital) continue;
            float v = p.Flesh - p.Stun + p.Rig;
            if (v < koPoint) Coma = down = true;
            else if (v < 0 && Coma) down = true;
        }
        if (!down) Coma = false;
        return down;
    }

    /// <summary>
    /// The passing-out point of starvation (<c>FUN_140657620</c>): (100 - K x f) / 100, K = lerp(min, max toughness ko point, toughness / 100), f 1
    /// with an empty stomach and 2 with food.
    /// </summary>
    public static float StarvationKoThreshold(GameConstants c, float toughness, bool foodInStomach)
    {
        float k = c.MinToughnessKoPoint + (c.MaxToughnessKoPoint - c.MinToughnessKoPoint) * (toughness * 0.01f);
        return (100 - k * (foodInStomach ? 2 : 1)) / 100;
    }

    /// <summary>
    /// The negative HP at which a character goes into a coma (<c>FUN_140643ae0</c>, <b>Verified</b>): -lerp(min, max toughness ko point, toughness x
    /// stats multiplier x 0.01) with the plain unclamped lerp (<c>FUN_140015b63</c>), so toughness past 100 goes past the max; -10 at toughness 0 and
    /// -85 at 100 in the base game. <paramref name="toughness"/> is the stat times the stats multiplier.
    /// </summary>
    public static float KoPoint(GameConstants c, float toughness) =>
        -(c.MinToughnessKoPoint + (c.MaxToughnessKoPoint - c.MinToughnessKoPoint) * (toughness * 0.01f));

    /// <summary>
    /// The wound degeneration multiplier lerp(<c>degeneration mult 1</c>, <c>degeneration mult 99</c>, toughness / 100): toughness 1 deteriorates
    /// about 57 times faster than 99.
    /// </summary>
    public static float DegenerationMult(GameConstants c, float toughness) =>
        c.DegenerationMult1 + (c.DegenerationMult99 - c.DegenerationMult1) * (toughness * 0.01f);

    /// <summary>
    /// The untreated damage fraction D of a part (<c>FUN_14064f5c0</c>): clamp(((M - h - b) x 100 / M - 20) / (90 - 20), 0, 1), x0.25 if h + b &gt;
    /// 0. Damage under 20% of M does nothing; 90% or more is full speed.
    /// </summary>
    public static float UntreatedDamage(float maxHp, float flesh, float bandage)
    {
        if (maxHp <= 0) return 1;
        float d = Math.Clamp(((maxHp - flesh - bandage) * 100 / maxHp - 20) / (90 - 20), 0, 1);
        return flesh + bandage > 0 ? d * 0.25f : d;
    }

    /// <summary>
    /// The hunger-rate situation factor (<c>FUN_1408837a0</c>, <b>Verified</b>): resting, knocked out or dead <c>bed hunger rate</c>; moving or
    /// fighting (not <paramref name="still"/>) 1 + (1 - e) x <c>encumbrance hunger rate</c>; else on a machine or chair its functionality's <c>hunger
    /// rate</c> (<paramref name="useRate"/>), idle (<paramref name="idle"/>) <see cref="IdleHungerRate"/>, otherwise 1 (CharStats <c>+0x178</c>'s
    /// default).
    /// </summary>
    public static float HungerSituationFactor(GameConstants c, bool resting, bool still, bool idle, float encumbranceFactor, float? useRate = null)
    {
        if (resting) return c.BedHungerRate;
        if (!still) return 1 + (1 - encumbranceFactor) * c.EncumbranceHungerRate;
        return useRate ?? (idle ? IdleHungerRate : 1);
    }

    /// <summary>
    /// <c>MedicalSystem::isProbablyDying</c> (<c>FUN_140884a70</c>, <b>Verified</b> decompile): a vital part (<c>death</c>) whose flesh plus its
    /// bandaged pool is below 0, so it stays below 0 even once its treated damage heals.
    /// </summary>
    public bool ProbablyDying
    {
        get
        {
            foreach (var p in _parts) if (p.IsVital && p.Flesh + p.Bandage < 0) return true;
            return false;
        }
    }

    /// <summary>
    /// <c>MedicalSystem::canGetUpWakeUp</c> (<c>FUN_140596460</c>, <b>Verified</b> decompile): not knocked out (<c>+0x161</c>), not dead
    /// (<c>+0x164</c>) and not kept down by starvation (<c>isHungerKO</c>). Meitou reads that last test as hunger at or above
    /// <see cref="StarvedBelow"/> only, so asking never arms the starvation limiter (the original's test does, whoever asks). The original never
    /// calls it (as far as could be traced, only its own stub refers to it); the medical tick's starvation knock-out keeps a starving character down.
    /// </summary>
    public bool CanGetUpWakeUp => !Unconscious && !Dead && Hunger >= StarvedBelow;

    /// <summary>
    /// <c>MedicalSystem::isReallyHungry</c> (<c>FUN_1404120e0</c>, <b>Verified</b> decompile): hunger (<c>+0x60</c>) below
    /// <see cref="ReallyHungryBelow"/>.
    /// </summary>
    public bool ReallyHungry => Hunger < ReallyHungryBelow;

    /// <summary>
    /// <c>MedicalSystem::canIkick</c> (<c>FUN_140883fa0</c>, <b>Verified</b> decompile): the crippled flag (<c>+0x160</c>, a leg down, set by the
    /// medical tick conscious or not; <c>isCrippled</c> <c>FUN_14051c790</c> reads the same byte, <see cref="Crawling"/> while conscious) clear,
    /// and both legs (the parts at <c>+0x80</c> / <c>+0x88</c>; here every part with a leg <c>collapse part</c>) up: flesh - stun + rig at least 0
    /// (<see cref="HealthPart.IsDown"/> false).
    /// </summary>
    public bool CanKick
    {
        get
        {
            if (LegsDown) return false;

            foreach (var p in _parts) if (p.IsLeg && p.IsDown) return false;
            return true;
        }
    }

    /// <summary>
    /// The hunger factor of a character standing still with no task (<c>FUN_1408837a0</c> literal; <b>Verified</b> in game, #134: the HUD's "Idle:
    /// 0.80x").
    /// </summary>
    public const float IdleHungerRate = 0.8f;

    #endregion

    #region KO time

    /// <summary>
    /// The terms of the KO time without the base (<c>FUN_1406447d0</c>): with k = lerp(<c>knockout mult 1</c>, <c>knockout mult 99</c>, toughness /
    /// 100), for each vital part (M - (h + s)) x k x 0.25 / M x 100; for each part with h - s &lt; 0, |h - s| x k x KO mult / M x 100; once |capacity
    /// - blood| x k x 0.5 / capacity x 100.
    /// </summary>
    public float KoTerms(in MedicalContext ctx)
    {
        var c = ctx.Constants;
        float k = c.KnockoutMult1 + (c.KnockoutMult99 - c.KnockoutMult1) * (ctx.Toughness / 100);
        float sum = 0;
        foreach (var p in _parts)
        {
            float m = p.MaxHp;
            if (m <= 0) continue;
            if (p.IsVital) sum += (m - (p.Flesh + p.Stun)) * k * 0.25f / m * 100;
            if (p.Flesh - p.Stun < 0) sum += MathF.Abs(p.Flesh - p.Stun) * k * p.Template.KoMult / m * 100;
        }
        float cap = Capacity(ctx);
        if (cap > 0) sum += MathF.Abs(cap - Blood) * k * 0.5f / cap * 100;
        return sum;
    }

    /// <summary>
    /// Caps a knock-out duration in seconds to <paramref name="maxSeconds"/> when positive.
    /// </summary>
    internal static float CapKoSeconds(float seconds, float maxSeconds) =>
        maxSeconds > 0 && seconds > maxSeconds ? maxSeconds : seconds;

    /// <summary>
    /// The KO time in seconds of character time: <c>knockout time base</c> (20) plus <see cref="KoTerms"/>, capped by
    /// <see cref="MedicalContext.MaxKoSeconds"/> when positive; 0 at a blood capacity of 0. There the
    /// original's blood term is 0 / 0 (a living body's blood is then exactly 0: held at the capacity, below -0 it dies), so its timer is NaN, which the
    /// next medical update's <c>timer &gt; 0</c> test sets to 0 (<c>FUN_1406447d0</c> divides at <c>14064493f</c> unguarded, <c>FUN_140652000</c>
    /// zeroes at <c>140652470</c>; <b>Verified</b>, disassembly): the knock-out ends on that update, as a 0 here does.
    /// </summary>
    public float KoTime(in MedicalContext ctx) =>
        Capacity(ctx) == 0 ? 0 : CapKoSeconds(ctx.Constants.KnockoutTimeBase + KoTerms(ctx), ctx.MaxKoSeconds);

    #endregion
}