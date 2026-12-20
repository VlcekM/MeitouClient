using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Movement;

/// <summary>
/// Boolean flags packed into <see cref="AnimationIntent.Flags"/>.
/// </summary>
[Flags]
public enum AnimationIntentFlags : ushort
{
    /// <summary>
    /// No flags set.
    /// </summary>
    None = 0,
    /// <summary>
    /// <see cref="AnimationIntent.HeldRate"/> is a flat clip rate regardless of the record's play speed (a bed's clip).
    /// </summary>
    HeldFlat = 1 << 0,
    /// <summary>
    /// Running toward a combat target out of the combat stance (<see cref="CharacterCold.CombatRunning"/>).
    /// </summary>
    Approaching = 1 << 1,
    /// <summary>
    /// Playing the bed clip backwards to leave a bed (<see cref="CharacterCold.LeavingBed"/>).
    /// </summary>
    LeavingBed = 1 << 2,
    /// <summary>
    /// Crouched posture (<see cref="CharacterCold.Crouched"/>).
    /// </summary>
    Crouched = 1 << 3,
    /// <summary>
    /// Standing up from staying low (<see cref="CharacterCold.StandingUp"/>).
    /// </summary>
    StandingUp = 1 << 4,
    /// <summary>
    /// Side-stepping in combat (<see cref="CharacterAnimation.Strafing"/>).
    /// </summary>
    Strafing = 1 << 5,
    /// <summary>
    /// Kneeling at a treatment (<see cref="FirstAid.FirstAidSystem.AtTreatment"/>).
    /// </summary>
    AtTreatment = 1 << 6,
    /// <summary>
    /// Character has an active ragdoll.
    /// </summary>
    HasRagdoll = 1 << 7,
    /// <summary>
    /// Character was a whole-body ragdoll on the previous tick.
    /// </summary>
    WasWholeRagdoll = 1 << 8,
    /// <summary>
    /// Character is incapacitated (unconscious or dead).
    /// </summary>
    Down = 1 << 9,
    /// <summary>
    /// Character's race swims (<see cref="Data.Gameplay.Bodies.RaceData.Swims"/>).
    /// </summary>
    Swims = 1 << 10,
    /// <summary>
    /// Drawn melee weapon of no skill class (<see cref="WeaponKinds.MeleeMark"/>).
    /// </summary>
    DrawnMeleeMark = 1 << 11,
    /// <summary>
    /// Animal sleeping on the ground (<c>Task_SleepOnFloor</c>).
    /// </summary>
    AnimalSleeping = 1 << 12,
    /// <summary>
    /// Character uses the animal animation path.
    /// </summary>
    Animal = 1 << 13,
    /// <summary>
    /// The server is playing the humanoid get-up action. No technique is active, so its progress field carries the action clock.
    /// </summary>
    GettingUp = 1 << 14,
}

/// <summary>
/// Compact animation state published by a dedicated server running <see cref="ServerScaling.AnimationProxy"/> so replicas can run full multi-layer
/// animation blending locally (<see cref="Replication.ReplicaAnimations"/>).
/// </summary>
public sealed record AnimationIntent
{
    #region Leg state bits

    /// <summary>
    /// Left leg is crippled or missing (health &lt;= 0).
    /// </summary>
    public const byte LegLeftCrippled = 1 << 0;

    /// <summary>
    /// Right leg is crippled or missing (health &lt;= 0).
    /// </summary>
    public const byte LegRightCrippled = 1 << 1;

    /// <summary>
    /// Character is prone (crawling or staying low).
    /// </summary>
    public const byte LegProne = 1 << 2;

    /// <summary>
    /// Left leg is injured enough to limp (0 &lt; health &lt;= 50).
    /// </summary>
    public const byte LegLeftLimping = 1 << 3;

    /// <summary>
    /// Right leg is injured enough to limp (0 &lt; health &lt;= 50).
    /// </summary>
    public const byte LegRightLimping = 1 << 4;

    /// <summary>
    /// Forced crawl from a crippled leg (<see cref="Bodies.MedicalState.Crawling"/>).
    /// </summary>
    public const byte LegCrawling = 1 << 5;

    /// <summary>
    /// Voluntary crouch-crawl (<see cref="Bodies.MedicalState.StayingLow"/>).
    /// </summary>
    public const byte LegStayingLow = 1 << 6;

    #endregion

    #region Fields

    /// <summary>
    /// Active combat technique, ranged pose, or mod move clip index (-1: none).
    /// </summary>
    public int Technique { get; init; } = -1;

    /// <summary>
    /// Normalised progress (0..1) of <see cref="Technique"/>, or clip seconds including the ragdoll blend delay for
    /// <see cref="AnimationIntentFlags.GettingUp"/>.
    /// </summary>
    public float TechniqueProgress { get; init; }

    /// <summary>
    /// Playback speed of <see cref="Technique"/> in clip seconds per second (1 when unset).
    /// </summary>
    public float TechniqueRate { get; init; } = 1;

    /// <summary>
    /// Active hit reaction clip index (-1: none).
    /// </summary>
    public int StumbleClip { get; init; } = -1;

    /// <summary>
    /// Tick when <see cref="StumbleClip"/> started (-1: none).
    /// </summary>
    public int StumbleStart { get; init; } = -1;

    /// <summary>
    /// Resolved held, cage, bed, work, or animal job clip index (-1: none).
    /// </summary>
    public int HeldClip { get; init; } = -1;

    /// <summary>
    /// Play rate multiplier (or flat rate when <see cref="AnimationIntentFlags.HeldFlat"/> is set) of <see cref="HeldClip"/>.
    /// </summary>
    public float HeldRate { get; init; } = 1;

    /// <summary>
    /// Explicit clip time in seconds for <see cref="HeldClip"/> (e.g. door bash swing); -1 when the clip advances on its own.
    /// </summary>
    public float HeldTime { get; init; } = -1;

    /// <summary>
    /// Hurt-part injury hold overlay clip index (-1: none).
    /// </summary>
    public int PainClip { get; init; } = -1;

    /// <summary>
    /// Elapsed seconds of a pickup, putdown, or stealth knockout clip (-1: none).
    /// </summary>
    public float LiftTime { get; init; } = -1;

    /// <summary>
    /// Low byte of <see cref="WeaponKinds"/> currently drawn in the right hand (0: none; <see cref="WeaponKinds.MeleeMark"/> is in
    /// <see cref="Flags"/>).
    /// </summary>
    public byte DrawnWeapon { get; init; }

    /// <summary>
    /// Water depth state 0..3 (<see cref="CharacterCold.WaterState"/>).
    /// </summary>
    public byte WaterState { get; init; }

    /// <summary>
    /// Packed leg health and prone/crawling flags (<see cref="LegLeftCrippled"/> and following constants).
    /// </summary>
    public byte LegState { get; init; }

    /// <summary>
    /// Packed <see cref="AnimationIntentFlags"/> bits.
    /// </summary>
    public ushort Flags { get; init; }

    #endregion

    #region Helpers

    /// <summary>
    /// Whether all bits of <paramref name="flag"/> are set in <see cref="Flags"/>.
    /// </summary>
    public bool Has(AnimationIntentFlags flag) => (Flags & (ushort)flag) != 0;

    /// <summary>
    /// Reconstructs the full <see cref="WeaponKinds"/> value from <see cref="DrawnWeapon"/> and <see cref="AnimationIntentFlags.DrawnMeleeMark"/>.
    /// </summary>
    public WeaponKinds DrawnWeaponKind() =>
        (WeaponKinds)DrawnWeapon | (Has(AnimationIntentFlags.DrawnMeleeMark) ? WeaponKinds.MeleeMark : WeaponKinds.None);

    /// <summary>
    /// Approximate left leg health percentage (0, 25, or 100) from <see cref="LegState"/>.
    /// </summary>
    public float LeftLegHealth() => (LegState & LegLeftCrippled) != 0 ? 0 : (LegState & LegLeftLimping) != 0 ? 25 : 100;

    /// <summary>
    /// Approximate right leg health percentage (0, 25, or 100) from <see cref="LegState"/>.
    /// </summary>
    public float RightLegHealth() => (LegState & LegRightCrippled) != 0 ? 0 : (LegState & LegRightLimping) != 0 ? 25 : 100;

    /// <summary>
    /// Whether this intent already equals all given field values, allowing the server to reuse the instance without allocating.
    /// </summary>
    internal bool Matches(int technique, float techniqueProgress, float techniqueRate, int stumbleClip, int stumbleStart,
        int heldClip, float heldRate, float heldTime, int painClip, float liftTime,
        byte drawnWeapon, byte waterState, byte legState, ushort flags) =>
        Technique == technique && TechniqueProgress == techniqueProgress && TechniqueRate == techniqueRate
        && StumbleClip == stumbleClip && StumbleStart == stumbleStart
        && HeldClip == heldClip && HeldRate == heldRate && HeldTime == heldTime
        && PainClip == painClip && LiftTime == liftTime
        && DrawnWeapon == drawnWeapon && WaterState == waterState && LegState == legState && Flags == flags;

    #endregion
}
