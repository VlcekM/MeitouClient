using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Movement;

/// <summary>
/// The animations a character plays: weighted clips (the movement blend by speed, an idle, a combat technique, a hit reaction) that cross-fade at
/// the CONSTANTS <c>animation blend rate</c>. Cold state of <see cref="CharacterCold"/>, changed only by <see cref="AnimationSystem"/>
/// in the character's own partition, hashed, and published as <see cref="AnimationLayer"/>s.
/// </summary>
public sealed class CharacterAnimation
{
    #region Layers

    /// <summary>
    /// Room for the layers of one character (engine choice: the original's layer lists grow without a cap, <b>Verified</b> <c>@ 1405b5270</c>; this
    /// is far above the most a fight needs, 5 in the base game).
    /// </summary>
    public const int MaxLayers = 16;

    /// <summary>
    /// One clip in play: the library index, its own time (seconds; unsynched clips only), its weight and the weight it is fading to.
    /// </summary>
    public struct Layer
    {
        /// <summary>
        /// The clip's index in the <see cref="AnimationLibrary"/> definitions.
        /// </summary>
        public int Definition;
        /// <summary>
        /// The clip's own time (seconds; unsynched clips only), its weight now and the weight it is fading to.
        /// </summary>
        public float Time, Weight, Target;

        /// <summary>
        /// Seconds of clip per second it last moved forwards at (the layer's play rate, +0x40): a block fading out plays backwards at it.
        /// </summary>
        public float Rate;

        /// <summary>
        /// The clip's length in seconds as the character's skeleton has it (set while the time advances; derived, not hashed): the sound events'
        /// fractions need it.
        /// </summary>
        public float Length;
    }

    /// <summary>
    /// The clips in play; the first <see cref="Count"/> are used.
    /// </summary>
    public readonly Layer[] Layers = new Layer[MaxLayers];
    /// <summary>
    /// How many of <see cref="Layers"/> are in play.
    /// </summary>
    public int Count;

    /// <summary>
    /// Phase of the synched movement clips in cycles (0..1): the lower and the upper body, and a walk fading into a run, stay in step.
    /// </summary>
    public float Phase;

    /// <summary>
    /// Per definition whether this body's rig plays it (1 yes, -1 no, 0 not asked), for the appearance <see cref="PlaysFor"/>.
    /// </summary>
    internal sbyte[]? Plays;
    /// <summary>
    /// The appearance <see cref="Plays"/> was filled for; another appearance starts it again.
    /// </summary>
    internal object? PlaysFor;

    /// <summary>
    /// The clip lengths of this body (<see cref="AnimationLengths.ForPerson"/>), for the appearance <see cref="LengthsFor"/>.
    /// </summary>
    internal AnimationLengths? BodyLengths;
    /// <summary>
    /// The appearance <see cref="BodyLengths"/> was taken for; another appearance takes them again.
    /// </summary>
    internal object? LengthsFor;

    /// <summary>
    /// Cycles per second the phase advances: written whenever the lower movement blend is picked (<b>Verified</b> <c>@ 14051d8e0</c>,
    /// <c>@ 14051d000</c>), kept while no such pick runs (standing out of combat, a technique): the legs go on stepping through their fade-out.
    /// </summary>
    public float PhaseRate;

    /// <summary>
    /// The idle chosen, and the seconds it still plays before another is chosen (-1 / 0: none yet).
    /// </summary>
    public int Idle = -1;
    /// <summary>
    /// The seconds the chosen <see cref="Idle"/> still plays before another is chosen.
    /// </summary>
    public float IdleLeft;

    /// <summary>
    /// A one-shot clip of the whole body that plays to its end (a hit reaction, the fall, getting up): the library index (-1: none), its time in
    /// seconds, and whether it is a hit reaction.
    /// </summary>
    public int Action = -1;
    /// <summary>
    /// The one-shot clip's time in seconds.
    /// </summary>
    public float ActionTime;
    /// <summary>
    /// Whether the one-shot clip is a hit reaction.
    /// </summary>
    public bool ActionIsStumble;

    /// <summary>
    /// Whether the drawn facing is still turning toward the logical yaw past an animal's turning gate (<c>AnimAnimal +0x304</c>,
    /// <c>0x1405b14e1..0x1405b14f5</c>, <b>Verified</b>): while set, <c>chooseAttack</c> returns no technique.
    /// </summary>
    internal bool AnimalTurning;

    /// <summary>
    /// Whether a clip it plays has <c>disables movement</c> (a bow, a reload, getting up): the movement system holds it still, its path kept.
    /// Derived, not hashed.
    /// </summary>
    public bool HoldsStill;

    /// <summary>
    /// The tick of the last hit a reaction was chosen for (-1: none), and whether the character was down (knocked out or dead) the last tick.
    /// </summary>
    public int SeenHit = -1;
    /// <summary>
    /// Whether the character was down (knocked out or dead) the last tick.
    /// </summary>
    public bool WasDown;

    /// <summary>
    /// The last replica step received a get-up clock from the server.
    /// </summary>
    internal bool RemoteGetUp;

    /// <summary>
    /// Whether the character was crawling from a leg down (posture 2) the last tick: its end starts the get-up (docs/game/ragdolls.md "Getting up").
    /// </summary>
    public bool WasCrawling;

    /// <summary>
    /// Whether it stood the last tick with its get-up still to start (<see cref="CharacterCold.GetUpWait"/>); on a replica, whether it stayed low,
    /// whose get-up only the server's clock starts.
    /// </summary>
    public bool WaitsToRise;

    /// <summary>
    /// The body's playback factor F = 2 - H (H the skeleton's movement scale; docs/animation.md "Movement"), 0 until a person's first tick sets
    /// it; an animal's is 1 / its live size, rewritten every tick as the original's <c>FUN_14052bad0</c> reads slot 0x390 at each pick.
    /// </summary>
    public float Rate;

    /// <summary>
    /// The held clip (a work clip) the character plays this tick (-1: none) and the factor its play speed is scaled by (the lock picker's skill
    /// speed). Derived, not hashed.
    /// </summary>
    public int HeldIndex = -1;
    /// <summary>
    /// The factor the held clip's play speed is scaled by (the lock picker's skill speed); 1 for none.
    /// </summary>
    public float HeldRate = 1;
    /// <summary>
    /// <see cref="HeldRate"/> is the held clip's rate itself, whatever its record's play speed (a bed's clip). Derived, not hashed.
    /// </summary>
    public bool HeldFlat;
    /// <summary>
    /// The held clip's time, set from the simulation (a basher's swing, so the blow lands at its frame); -1: the clip runs on its own. Derived,
    /// not hashed.
    /// </summary>
    public float HeldTime = -1;

    /// <summary>
    /// Active technique clip tracked by the server animation proxy for root-motion deltas (-1: none). Derived, not hashed.
    /// </summary>
    internal int ProxyTechClip = -1;

    /// <summary>
    /// Last clip time of <see cref="ProxyTechClip"/> on the server animation proxy. Derived, not hashed.
    /// </summary>
    internal float ProxyTechTime;

    /// <summary>
    /// Active posture-transition clip tracked by the server animation proxy (crouch or bed exit; -1: none). Derived, not hashed.
    /// </summary>
    internal int ProxyPostureClip = -1;

    /// <summary>
    /// Elapsed clip time of <see cref="ProxyPostureClip"/> on the server animation proxy. Derived, not hashed.
    /// </summary>
    internal float ProxyPostureTime;

    #endregion

    #region Speed

    /// <summary>
    /// The last <see cref="SpeedWindow"/> speeds, oldest overwritten first (<see cref="SmoothSpeed"/>).
    /// </summary>
    public readonly float[] Speeds = new float[SpeedWindow];
    /// <summary>
    /// How many speeds <see cref="SmoothSpeed"/> has taken in all; the next goes to slot count mod window.
    /// </summary>
    public int SpeedCount;
    /// <summary>
    /// The speed window's length and how many samples at each end it drops, at a full window of <see cref="SpeedWindow"/> samples.
    /// </summary>
    public const int SpeedWindow = 8, SpeedTrim = 3;

    /// <summary>
    /// Side steps (docs/animation.md "Side steps"): whether the fighter is in its side-stepping state, the seconds before that state may flip again,
    /// its side speed (units per second, positive to its right; 0 out of the state) and the share of the legs the side-step clip has.
    /// </summary>
    public bool Strafing;
    /// <summary>
    /// The seconds before the side-stepping state may flip again, the side speed (units per second, positive to the right) and the side-step clip's
    /// share of the legs.
    /// </summary>
    public float StrafeTimer, StrafeSpeed, StrafeShare;

    /// <summary>
    /// The facing the body is drawn at (radians, as <c>CharacterHot.Yaw</c>) and whether it is set: it chases the character's facing at a limited
    /// rate (<see cref="AnimationSystem.FollowFacing"/>). Derived for drawing, not hashed.
    /// </summary>
    public float DrawYaw;
    /// <summary>
    /// Whether <see cref="DrawYaw"/> has been set.
    /// </summary>
    public bool HasDrawYaw;

    /// <summary>
    /// Discard pre-boarding movement and keep the carrier's velocity out of the rider's gait.
    /// </summary>
    internal float SeatedSpeed()
    {
        SpeedCount = 0;
        (Strafing, StrafeTimer, StrafeSpeed, StrafeShare) = (false, 0, 0, 0);

        return 0;
    }

    /// <summary>
    /// The speed the animations see (docs/animation.md "Movement", <b>Verified</b>): of the last 8 samples, sorted, the 3 lowest and 3 highest
    /// dropped and the middle two averaged (fewer samples at the start: the trimmed middle of those there are). Kenshi samples every frame; here
    /// every tick, so the window is <paramref name="window"/> ticks (<see cref="WindowFor"/>: as many seconds as 8 frames at 60 fps) with the trim
    /// scaled alike (engine).
    /// </summary>
    public float SmoothSpeed(float raw, int window = SpeedWindow)
    {
        window = Math.Clamp(window, 1, SpeedWindow);
        Speeds[SpeedCount++ % window] = raw;
        int n = Math.Min(SpeedCount, window);
        Span<float> sorted = stackalloc float[SpeedWindow];
        Speeds.AsSpan(0, n).CopyTo(sorted);
        sorted = sorted[..n];
        sorted.Sort();
        int trim = Math.Min(SpeedTrim * window / SpeedWindow, (n - 1) / 2);
        float sum = 0;
        for (int i = trim; i < n - trim; i++)
            sum += sorted[i];

        return sum / (n - 2 * trim);
    }

    /// <summary>
    /// The window of <see cref="SmoothSpeed"/> for a tick of <paramref name="dt"/> seconds: the 8 samples of 60 fps frames in ticks (4 at 30 Hz).
    /// </summary>
    public static int WindowFor(float dt) => Math.Clamp((int)MathF.Round(SpeedWindow / (60 * dt)), 1, SpeedWindow);

    #endregion

    #region Hashing

    /// <summary>
    /// Adds the hashed animation state to <paramref name="h"/>: the layers in play, the phase, idle, one-shot and hit state, the playback factor and
    /// the speed window (derived fields left out).
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Count);
        for (int i = 0; i < Count; i++)
        {
            h.Add(Layers[i].Definition);
            h.Add(Layers[i].Time);
            h.Add(Layers[i].Weight);
            h.Add(Layers[i].Target);
            h.Add(Layers[i].Rate);
        }

        h.Add(Phase);
        h.Add(PhaseRate);
        h.Add(Idle);
        h.Add(IdleLeft);
        h.Add(Action);
        h.Add(ActionTime);
        h.Add(ActionIsStumble);
        h.Add(SeenHit);
        h.Add(WasDown);
        h.Add(WasCrawling);
        if (WaitsToRise) h.Add(0x57745269);
        h.Add(Rate);
        h.Add(SpeedCount);
        foreach (float s in Speeds)
            h.Add(s);

        h.Add(HasDrawYaw);
        h.Add(DrawYaw);   // the sight cone reads it (SightMap)
        if (AnimalTurning) h.Add(0x416E5472);

        // only once set, so worlds without fights hash as before
        if (Strafing || StrafeTimer != 0 || StrafeSpeed != 0 || StrafeShare != 0)
        {
            h.Add(0x53747266);
            h.Add(Strafing);
            h.Add(StrafeTimer);
            h.Add(StrafeSpeed);
            h.Add(StrafeShare);
        }
    }

    #endregion
}

/// <summary>
/// Picks each character's animation layers from its movement, stance and fight and advances their times in game time (docs/simulation.md
/// "Animation", the original's rules in docs/animation.md). Runs after movement and combat, in the Act phase, and writes only its own characters'
/// cold animation state and, for root motion, their position.
/// <list type="bullet">
/// <item><b>Verified</b> (decompilation, docs/animation.md): every movement clip that fits plays at once, weighted by a sigmoid of its speed ramp and
/// its leg ramp, normalised per body half; a synched clip's phase advances F x v x the weighted <c>play speed</c> cycles per second, an unsynched one
/// F x <c>play speed</c> x v clip seconds per second; weights move linearly towards their targets; hit reactions are chosen by <c>stumbles</c>,
/// <c>big stumble</c> and <c>stumble from</c>; <c>relocates</c> clips, attacks and dodges move the character by their <c>Bip01</c> track; getting up
/// plays <c>standing up 3</c> to 86 %.</item>
/// <item><b>Engine choice</b>: the blend rate is the same for every clip; in combat a standing character holds an upper-body guard idle over the
/// lower movement blend; techniques cut a hit reaction short; a character going down without a ragdoll (<see cref="Ragdolls"/>) falls with
/// <c>dodgefall</c>; down, it lies in <c>sleeponfloor</c> (under a ragdoll, the bones without a body); a character counts as moving from
/// <see cref="MovingSpeed"/> units per second.</item>
/// </list>
/// </summary>
public sealed class AnimationSystem(
    AnimationLibrary library,
    AnimationLengths lengths,
    float blendRate = 4,
    CombatSystem? combat = null) : ITickSystem, IAnimationSource
{
    #region Setup

    /// <summary>
    /// Speed below which a character stands: the original stands only at a filtered speed of exactly 0 (docs/animation.md); this only filters float
    /// noise.
    /// </summary>
    public const float MovingSpeed = 0.05f;

    /// <summary>
    /// Getting up ends when <c>standing up 3</c> is this far through (<b>Verified</b>, <c>Task_GetUp</c>).
    /// </summary>
    public const float GetUpEnd = 0.86f;

    /// <summary>
    /// The animation definitions (clips by index) the system picks from.
    /// </summary>
    public AnimationLibrary Library { get; } = library;
    /// <summary>
    /// The clips' lengths, for one-shot ends and the get-up time.
    /// </summary>
    public AnimationLengths Lengths { get; } = lengths;

    /// <summary>
    /// The CONSTANTS <c>animation blend rate</c> (fcs.def default 4, "1 is very slow"): weight per second.
    /// </summary>
    public float BlendRate { get; } = blendRate;

    /// <summary>
    /// The skeleton rigs, to know which clips a body can play (<see cref="Plays"/>); null: every clip plays (tests, headless worlds).
    /// </summary>
    public CharacterRigs? Rigs { get; init; }

    /// <summary>
    /// Whether the character's skeleton has the clip of definition <paramref name="index"/>. <b>Verified</b> (<c>FUN_1405b5c30</c>, the layer
    /// manager's update): a layer whose animation the entity lacks is deleted before the weights are summed or scaled, so it never takes weight from
    /// the others. A clip only a mod's other-sex animation file holds is such a one.
    /// </summary>
    bool Plays(CharacterAnimation a, CharacterCold cold, int index)
    {
        if (Rigs is null || cold.Appearance is not { } look) return true;

        if (!ReferenceEquals(a.PlaysFor, look) || a.Plays is null) (a.PlaysFor, a.Plays) = (look, new sbyte[Library.Definitions.Count]);
        ref sbyte known = ref a.Plays[index];
        var def = Library.Definitions[index];
        if (known == 0) known = (sbyte)(Rigs.Plays(look, def.Name, def.Category != AnimationLibrary.AnimalCategory ? def.Id : null) ? 1 : -1);
        return known > 0;
    }

    /// <summary>
    /// The clip lengths of a person's body: its linked animation files' clips before the base skeletons' (<see cref="AnimationLengths.ForPerson"/>),
    /// as its rig plays them, so a looping clip's time wraps where the drawn clip ends. Kept per appearance. The one-shot ends (an action, a lift)
    /// stay on <see cref="Lengths"/>, the table their timers in the combat and carry systems read.
    /// </summary>
    AnimationLengths LengthsOf(CharacterAnimation a, CharacterCold cold)
    {
        var look = cold.Appearance;
        if (!ReferenceEquals(a.LengthsFor, look) || a.BodyLengths is null) (a.LengthsFor, a.BodyLengths) = (look, Lengths.ForPerson(look));
        return a.BodyLengths;
    }

    /// <summary>
    /// The ragdolls (null: none; the fall and lying clips stand in for them). Read in the parallel phase: the last tick's state.
    /// </summary>
    public Ragdolls.IRagdollState? Ragdolls { get; set; }

    #endregion

    #region Clips

    /// <summary>
    /// The clip a knocked-out or dead character lies in: <c>sleeponfloor</c>, -1 when the data has none.
    /// </summary>
    int LyingClip { get; } = library.IndexOf("sleeponfloor");

    /// <summary>
    /// The whole-body clips held while a character bandages a patient (<c>medic</c>) or rests (<c>sitting idle</c>); -1 when the data has none. A
    /// held clip like the lying one (engine choice).
    /// </summary>
    int TreatingClip { get; } = library.IndexOf("medic");
    /// <summary>
    /// The clip a character rests on the ground with.
    /// </summary>
    public const string RestingClipName = "sitting idle";
    /// <summary>
    /// The sitting clip of a character resting with no chair clip (<see cref="RestingClipName"/>); -1 when the data has none.
    /// </summary>
    int RestingClip { get; } = library.IndexOf(RestingClipName);

    /// <summary>
    /// The chairs' sitting clips by record name (looked up on every worker).
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _sitClips = new(StringComparer.Ordinal);

    /// <summary>
    /// The library index of the clip named <paramref name="name"/>, looked up once per name; -1 when there is none.
    /// </summary>
    int SitClipOf(string name) =>
        string.IsNullOrEmpty(name) ? -1
            : _sitClips.TryGetValue(name, out int idx) ? idx : _sitClips.GetOrAdd(name, static (n, lib) => lib.IndexOf(n), Library);

    /// <summary>
    /// The whole-body clip held while a character takes a building apart (<c>stonemine</c>, <b>Verified</b>: <c>Task_Dismantle</c>); -1 when the data
    /// has none.
    /// </summary>
    int DismantlingClip { get; } = library.IndexOf("stonemine");

    /// <summary>
    /// Whether the character swings at a door or wall this tick (<see cref="CharacterCold.BashSwing"/>, stamped by the lock system each update in
    /// reach). -1 is never: at tick 0, the first after a load, -1 is also tick - 1, and every character took the swing's stonemine pose (held while
    /// its zone loaded and it lay dormant: a squad loaded paused stood in it, Observed, save big_squad).
    /// </summary>
    static bool Swinging(CharacterCold cold, long tick) => cold.BashSwing >= 0 && cold.BashSwing >= tick - 1;

    /// <summary>
    /// Construction work ran this tick or the last (the serial work follows animation). A stationary worker still awaiting its path stays idle.
    /// </summary>
    static bool Building(CharacterCold cold, long tick) => cold.BuildWorkTick >= 0 && cold.BuildWorkTick >= tick - 1;

    /// <summary>
    /// Whether the character picked or cut a lock this update or the last: a cage's or a container's, a door's on the way, or shackles (its own
    /// or another's). Cutting plays the pick's clip (FUN_140359f80, #2090).
    /// </summary>
    static bool Picking(CharacterCold cold, long tick)
    {
        bool picks = cold.PickingLock is not null || cold.DoorWay is not null
            || cold is { ForcingLock: not null, Force: Locks.LockForce.Tools }
            || cold.Shackles is { Work: Locks.ShackleWork.Pick or Locks.ShackleWork.Cut };
        return picks && cold.PickWork.Tick >= tick - 1;
    }

    /// <summary>
    /// The swing clip's time from the basher's phase (<see cref="CharacterCold.BashTime"/>, seconds into the cycle): the clip runs at its play
    /// speed, a human's <c>stonemine</c> at its record's and an animal's technique at its <c>anim speed mult</c>, so the blow lands at 0.6 of it
    /// (<c>FUN_140348c10</c>).
    /// </summary>
    static float SwingTime(CharacterCold cold, float rate) => MathF.Max(cold.BashTime, 0) * rate;

    /// <summary>
    /// An animal's swing this tick: its door-bash attack technique's clip (<see cref="CombatSystem.AnimalBashTechnique"/>) and its play rate; -1
    /// when it does not swing or has none.
    /// </summary>
    (int Clip, float Rate) AnimalSwing(CharacterCold cold, long tick) =>
        Swinging(cold, tick) && combat?.AnimalBashTechnique(cold) is { } own && Library.IndexOfTechnique(own.StringId) is >= 0 and var clip
            ? (clip, MathF.Max(own.AnimSpeedMult, 0.1f))
            : (-1, 0);

    /// <summary>
    /// The crouch clip Task_Crouch plays forwards and Task_UnCrouch backwards (<c>squat T</c>, FUN_140346360 / FUN_140345fb0).
    /// </summary>
    int SquatClip { get; } = library.IndexOf("squat T");

    /// <summary>
    /// The carrier's lift clip (<c>shoulder lift left</c>, played backwards to put down); -1 when the data has none.
    /// </summary>
    int LiftClip { get; } = library.IndexOf(Carrying.CarrySystem.LiftClip);

    /// <summary>
    /// The overlay that holds a carrier's arm on the body (<c>carrying left arm only</c>: <c>override L arm</c>, every other bone deleted):
    /// <b>Verified</b>, <c>FUN_140520000</c> plays it every frame a character carries.
    /// </summary>
    int CarryArmClip { get; } = library.IndexOf("carrying left arm only");
    /// <summary>
    /// The stealth knock-out clip (<c>knockout</c>) the attacker plays; -1 when the data has none.
    /// </summary>
    int KnockoutClip { get; } = library.IndexOf(Carrying.CarrySystem.KnockoutClip);

    /// <summary>
    /// A carried body's held pose (<c>carry me</c>, a category 3 record the library appends); -1 when the data has none.
    /// </summary>
    int CarriedClip { get; } = library.IndexOf(Carrying.CarrySystem.CarriedClip);

    #endregion

    #region Held clips

    /// <summary>
    /// The rate an operator plays its machine's clip at, times the record's <c>play speed</c>, at skill 0 of the machine's <c>stat used</c>, and so
    /// a sitter's on a chair, which has no stat (Verified, Task_OperateMachine's update FUN_14035bc90; docs/animation.md "At a machine or on a
    /// seat").
    /// </summary>
    public const float OperateRateUnskilled = 0.55f;

    /// <summary>
    /// The operating rate at skill 100, and the most it reaches (same source).
    /// </summary>
    const float OperateRateSkilled = 2, OperateRateMax = 1.5f;

    /// <summary>
    /// The rate of a bed's clip under a character out cold in it, whatever the record's <c>play speed</c> (Observed, the out-of-combat pick
    /// @ 140520500). A sleeper's task plays the clip at its <c>play speed</c> (docs/animation.md "In a bed or a cage").
    /// </summary>
    const float BedRate = 0.1f;

    /// <summary>
    /// The rate of the clip of the machine or seat the character uses (<see cref="OperateRateUnskilled"/> and on): by its level in the machine's
    /// stat, 0 for one without a stat (a chair); 1 for a gunner, whose clip is not the functionality's. A seated NPC's seat counts as one without a
    /// stat (engine choice: the town seats have none).
    /// </summary>
    static float OperateRateOf(CharacterTask task, CharacterCold cold)
    {
        if (task == CharacterTask.Operate && cold.OperateFunctionality is null) return 1;

        var stat = (StatsEnumerated)(task == CharacterTask.Operate ? cold.OperateStat : 0);
        float skill = stat > 0 ? Production.ProductionSystem.Effective(cold, stat) : 0;
        return MathF.Min(OperateRateUnskilled + (OperateRateSkilled - OperateRateUnskilled) * skill * 0.01f, OperateRateMax);
    }

    /// <summary>
    /// The held clip of a task (-1: none). Building, delivering materials and prospecting play the medic clip (Verified, Task_Build,
    /// Task_AddMaterialsToBuilding and Task_Prospecting). Resting on a chair plays the clip its functionality names ("sitting chair"), else sitting
    /// on the floor. A mod's clip comes first (<see cref="Carriers.ModClip"/>).
    /// </summary>
    int HeldClip(CharacterTask task, CharacterCold cold, long tick) => task switch
    {
        // A mod's clip (Meitou, Carriers.ModClip) while its tick is current, whatever the task: a seat's, a mod's handiwork.
        _ when ModHeld(cold, tick) is >= 0 and var held => held,
        // Standing up from staying low plays the crouch clip backwards
        // (Task_UnCrouch, FUN_140345fb0 / FUN_140346090: squat T at rate -1; see FinishStandUp).
        _ when cold.StandingUp && SquatClip >= 0 => SquatClip,
        // A crouch goal (Task_Crouch 27 plays it forwards, Task_UnCrouch 28 backwards); the stance byte follows (FinishCrouch).
        _ when CrouchGoal(cold) != 0 && SquatClip >= 0 => SquatClip,
        // A basher plays stonemine at speed 1 every update it is in reach of its door or wall (Task_BashDoor, FUN_140348c10, Verified; #1336).
        _ when Swinging(cold, tick) && DismantlingClip >= 0 => DismantlingClip,
        // The lock picker plays the cage's `animation lockpick`, else the medic clip every update it picks
        // (Task_PickLock, FUN_140359160; the crawler's kneeling clip is chosen in Crawl).
        _ when Picking(cold, tick)
            => (cold.PickWork.Clip is { } pick ? SitClipOf(pick) : -1) is >= 0 and var picking ? picking : TreatingClip,
        CharacterTask.Build or CharacterTask.DeliverMaterials when Building(cold, tick) => TreatingClip,
        CharacterTask.Prospect => TreatingClip,
        // A medic kneels only at a patient keeping still (Task_FirstAid's update plays the clip; FirstAidSystem);
        // waiting for one that moves it stands.
        CharacterTask.Treat => cold.TreatKneels ? TreatingClip : -1,
        // An NPC looting a body it has reached (Observed, Task_Loot_AI) or a forager waiting at one
        // (Task_Loot_ResourcesWeHaveStorageFor); the player's own take is instant.
        CharacterTask.Loot when (!cold.IsPlayer || cold.Foraging) && cold.LiftTime >= 0 => TreatingClip,
        CharacterTask.Rest => cold.Ai?.SitClip is { } sit && SitClipOf(sit) is >= 0 and var chair ? chair : RestingClip,
        CharacterTask.Dismantle when Building(cold, tick) => DismantlingClip,
        CharacterTask.Idle when cold.Gunning is not null && SitClipOf(Production.ProductionSystem.TurretClip) is >= 0 and var gunning => gunning,
        // An operator at work plays its functionality's clip (Observed, Task_OperateMachine; stonemine without one).
        CharacterTask.Operate
            => cold.Operating ? cold.OperateClip is { } clip && SitClipOf(clip) is >= 0 and var used ? used : DismantlingClip : -1,
        // In a bed: the clip its functionality names (Observed, Task_UseBed: sleepinbed, sleeponfloor), else lying on the floor.
        CharacterTask.Sleep
            => cold.InSomething != Locks.HeldState.Bed ? -1 : cold.OperateClip is { } bed && SitClipOf(bed) is >= 0 and var lain ? lain : LyingClip,
        // A captor killing, eating or processing a captive (Task_KillPrisoner, Task_EatPrisoner, Task_ProcessNewSlave, Observed).
        CharacterTask.Idle when cold.ActionClip is { } act && SitClipOf(act) is >= 0 and var acting => acting,
        _ => -1,
    };

    #endregion

    #region Hit reactions

    /// <summary>
    /// Whether the hook is set; set once while the system is made. The combat system asks this system for its hit reaction clips (it owns the stun,
    /// this system the clips).
    /// </summary>
    readonly bool _stumbleHook = Hook(combat, library, lengths);

    /// <summary>
    /// Gives <paramref name="combat"/> the hit reaction chooser, the get-up time of <c>standing up 3</c> and an animal's get-up time; false without a
    /// combat system.
    /// </summary>
    static bool Hook(CombatSystem? combat, AnimationLibrary library, AnimationLengths lengths)
    {
        if (combat is null) return false;

        combat.StumbleChooser = (cold, part, big, side, roll) => ChooseStumble(library, lengths, cold, part, big, side, roll);
        int getUp = library.IndexOf("standing up 3");
        combat.GetUpClipSeconds = getUp >= 0 ? GetUpSeconds(library, lengths, getUp) : 0;
        var plans = new AnimalPlans(library, lengths);
        combat.AnimalGetUpSeconds = (cold, roll) => AnimalGetUpSeconds(library, plans, cold, roll);
        return true;
    }

    /// <summary>
    /// The seconds definition <paramref name="index"/> plays until <see cref="GetUpEnd"/> of its clip, at its play speed.
    /// </summary>
    static float GetUpSeconds(AnimationLibrary library, AnimationLengths lengths, int index)
    {
        var definition = library.Definitions[index];
        float speed = definition.PlaySpeed > 0 ? definition.PlaySpeed : 1;
        return lengths.Of(definition.Clip) * GetUpEnd / speed;
    }

    /// <summary>
    /// An animal's get-up time (docs/game/ragdolls.md "Getting up"): one of its idles drawn by <c>idle chance</c> with <paramref name="roll"/>, played
    /// to <see cref="GetUpEnd"/> at its play speed; 0 with no idle; null for a character that is no animal.
    /// </summary>
    static float? AnimalGetUpSeconds(AnimationLibrary library, AnimalPlans plans, CharacterCold cold, float roll)
    {
        if (library.Animal(cold.RecordId) is not { } animal) return null;
        var plan = plans.Of(animal, cold.Race?.StringId ?? cold.Appearance?.Race.StringId);
        int idle = Drawn(plan.Idles, roll);
        if (idle < 0) return 0;

        var definition = library.Definitions[idle];
        float speed = definition.PlaySpeed > 0 ? definition.PlaySpeed : 1;
        return plan.Lengths.Of(definition.Clip) * GetUpEnd / speed;
    }

    #endregion

    #region Falls and ranged clips

    /// <summary>
    /// The fall (without a ragdoll) and getting up.
    /// </summary>
    readonly int _fall = library.IndexOfAny("Dodge back fall"), _getUp = library.IndexOf("standing up 3");

    /// <summary>
    /// The crossbow clips (RANGED records, played by the combat system's timing).
    /// </summary>
    readonly int _aimClip = library.IndexOf(AnimationLibrary.RangedAimRecord), _defaultReload = library.IndexOf(AnimationLibrary.RangedReloadRecord);
    /// <summary>
    /// The reload clips by RANGED <c>reload anim</c> id, looked up once each.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _reloadClips = new(StringComparer.Ordinal);
    /// <summary>
    /// The idle stance clips by ANIMATION record name, looked up once each.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _stanceClips = new(StringComparer.Ordinal);

    /// <summary>
    /// The character's own idle stance (its appearance's <c>idle stance</c>, an ANIMATION record name), -1 when it has none or the data lacks it.
    /// </summary>
    int OwnStance(CharacterCold cold) =>
        cold.Appearance?.Body?.IdleStance is { } name ? _stanceClips.GetOrAdd(name, static (key, lib) => lib.IndexOf(key), Library) : -1;

    /// <summary>
    /// The reload clip of the character's crossbow: its record's <c>reload anim</c>, else <c>reload 1 phase</c>.
    /// </summary>
    int ReloadClip(CharacterCold cold) => cold.Fighter?.Crossbow is { Data.ReloadAnimId: { Length: > 0 } id }
        ? _reloadClips.GetOrAdd(id, static (key, lib) => lib.IndexOfRecord(key), Library) is >= 0 and var k ? k : _defaultReload
        : _defaultReload;

    #endregion

    #region Animating

    /// <summary>
    /// Scratch lists of the thread running a partition, kept between ticks (Update clears them on entry).
    /// </summary>
    [ThreadStatic] static List<(int Index, float Weight)>? s_lowerScratch, s_upperScratch;

    /// <summary>
    /// The parallel step: each living, awake character stepping this tick gets its speed (signed along the facing in a fight), its layers updated for
    /// its task, combat view and ragdoll, the root motion applied and its drawn facing followed.
    /// </summary>
    public void Act(World world, Partition part, EffectBuffer effects)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;
        var wantedLower = s_lowerScratch ??= [];
        var wantedUpper = s_upperScratch ??= [];
        _prisonPoseFix = world.PrisonPoseFix;   // every partition writes the same value
        _cagedAnimalFix = world.CagedAnimalFix;
        _tickSeconds = world.TickSeconds;
        bool proxy = world.Settings.Server is { AnimationProxy: true };
        foreach (int i in world.Awake(part))
        {
            // a far character's step covers the ticks since its last (the far cadence, World.StepTicks); one off screen runs on twice the time, as its movement does
            var cold = table.Cold(i)!;
            float dt = world.StepSeconds(i) * MovementSystem.OffViewTimeFactor(world, i, cold, prev[i].Position);
            var a = cold.Animation ??= new CharacterAnimation();
            var v = CappedToMoved(next[i].Velocity, prev[i].Position, next[i].Position, dt);
            float speed = v.Length();
            bool approaching = Approaching(table, i, cold);
            if (cold.InCombat && !approaching)
                speed = StrafeAlongFacing(world, i, a, v, next[i].Yaw, dt);
            else
                (a.Strafing, a.StrafeTimer, a.StrafeSpeed, a.StrafeShare) = (false, 0, 0, 0);

            speed = cold.ModHold is { Seated: true } ? a.SeatedSpeed() : a.SmoothSpeed(speed, CharacterAnimation.WindowFor(dt));
            var id = table.IdOf(i);
            var ragdoll = Ragdolls is { } r ? new RagdollView(r.HasRagdoll(cold), r.WasWhole(id)) : default;
            var view = ViewOf(world, id, cold, dt);
            var task = (CharacterTask)next[i].Task;
            var root = proxy
                ? ActProxy(a, cold, speed, dt, world.Tick, view, task, ragdoll, approaching)
                : Update(a, cold, speed, dt, world.Seed, Rng.Key(id), world.Tick, wantedLower, wantedUpper, view, task, ragdoll, approaching);
            if (root != Vector2.Zero && !OnSeat(task, cold)) Relocate(world, i, ref next[i], root, a);
            bool drawTurns = cold.InCombat && !approaching && cold.CarriedBy.IsNone;
            bool free = cold.CarriedBy.IsNone && cold.InSomething == Locks.HeldState.None && cold.ModHold is null
                && cold.Medical is not { Incapacitated: true };
            FollowFacing(a, next[i].Yaw, drawTurns, free, dt, cold.Animal?.TurnRate ?? 0);
        }
    }

    /// <summary>
    /// The original's animation speed is the displacement the physics step really made (docs/animation.md "Speed the animations see"): a walker held
    /// by a wall, a crowd or a body it cannot pass keeps its commanded velocity here, so it is taken no faster than it moved (never faster than
    /// commanded).
    /// </summary>
    static Vector3 CappedToMoved(Vector3 velocity, Vector3 from, Vector3 to, float dt)
    {
        float commanded = velocity.Length();
        if (commanded <= 0) return velocity;

        float moved = MathF.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z)) / dt;
        return moved < commanded ? velocity * (moved / commanded) : velocity;
    }

    /// <summary>
    /// In combat the speed is signed along the facing: backing off is negative and picks the clips with a negative move speed; the side speed drives
    /// the side steps. Returns that forward speed and updates the side-stepping state.
    /// </summary>
    static float StrafeAlongFacing(World world, int slot, CharacterAnimation a, Vector3 v, float yaw, float dt)
    {
        float sin = StrictMathF.Sin(yaw), cos = StrictMathF.Cos(yaw);
        float forward = v.X * sin + v.Z * cos;
        ulong roll = Rng.Hash(world.Seed, Rng.Key(world.Characters.IdOf(slot)), RngPurpose.Animation, 0x5354524146UL);
        Strafe(a, forward, v.Z * sin - v.X * cos, StrafeOnRatio(roll), StrafeOffRatio(roll), dt);
        return forward;
    }

    #endregion

    #region Drawn facing

    /// <summary>
    /// Radians per second the drawn body turns towards the character's facing in the combat stance and out of it (<b>Verified</b>,
    /// <c>AnimationClass</c> slot 8 <c>@ 1405b24e0</c>: a half-angle step of 2 x dt, 5 times that unless the stance flag is 1, taken as a rotation by
    /// 2 x the step).
    /// </summary>
    public const float CombatDrawTurn = 4, DrawTurn = 20;

    /// <summary>
    /// The drawn body follows the facing (<paramref name="yaw"/>) by at most <see cref="CombatDrawTurn"/> (in the combat stance, <paramref
    /// name="combat"/>) or <see cref="DrawTurn"/> rad/s for humans, or <c>0.2 * animalTurnRate</c> rad/s for animals (<c>AnimAnimal::vslot_8</c>
    /// <c>0x1405b1370</c>, <b>Verified</b>), taking it at once while the character is not free (carried, held, down) or has no drawn facing yet
    /// (<b>Verified</b>: the original sets the node directly for an imprisoned character; engine choice for the other states). Sets
    /// <see cref="CharacterAnimation.AnimalTurning"/> while an animal's remaining yaw delta exceeds <c>10 * step</c> (<c>2 * dt * turnRate</c>).
    /// </summary>
    internal static void FollowFacing(CharacterAnimation a, float yaw, bool combat, bool free, float dt, float animalTurnRate = 0)
    {
        if (!a.HasDrawYaw || !free)
        {
            a.DrawYaw = yaw;
            a.HasDrawYaw = true;
            a.AnimalTurning = false;
            return;
        }

        float delta = MathF.IEEERemainder(yaw - a.DrawYaw, MathF.Tau);
        float step = (animalTurnRate > 0 ? 0.2f * animalTurnRate : combat ? CombatDrawTurn : DrawTurn) * dt;
        a.AnimalTurning = animalTurnRate > 0 && MathF.Abs(delta) > 10 * step;
        a.DrawYaw = MathF.Abs(delta) <= step ? yaw : a.DrawYaw + MathF.CopySign(step, delta);
    }

    #endregion

    #region Combat stance

    /// <summary>
    /// Whether a fighter is running at its target out of the combat stance (<see cref="CharacterCold.CombatRunning"/> or a path chase
    /// <see cref="Combat.SteerState.ChaseTarget"/>, states 10/11): it keeps the plain walk and run clips until it is near and on a clear line
    /// (docs/game/combat.md "Combat stance").
    /// </summary>
    internal bool Approaching(CharacterTable table, int slot, CharacterCold cold) =>
        cold.InCombat && (cold.CombatRunning || cold.Steer is { ChaseTarget: >= 0 }) && table.Next[slot].Task == (byte)CharacterTask.Attack;

    /// <summary>
    /// Seconds the side-stepping state holds after it flips (<c>CombatMovementController::combatMovementUpdate</c>, <b>Observed</b>).
    /// </summary>
    public const float StrafeHoldSeconds = 1;

    /// <summary>
    /// The side-to-forward ratio over which a fighter starts side-stepping, 1.5 + 3r per character (FORWARD_THRESHOLD,
    /// <c>setupCombatMovementVariables</c>, <b>Observed</b>).
    /// </summary>
    static float StrafeOnRatio(ulong roll) => 1.5f + 3 * Rng.Float(roll);

    /// <summary>
    /// The forward-to-side ratio over which it stops, 1.5 + 2r (STRAFE_THRESHOLD, same source).
    /// </summary>
    static float StrafeOffRatio(ulong roll) => 1.5f + 2 * ((roll & 0xFFFFFF) * (1f / (1 << 24)));

    /// <summary>
    /// The side-stepping state of a fighter in its stance (docs/animation.md "Side steps", <b>Observed</b> from <c>combatMovementUpdate</c> and
    /// <c>combatMovementAnimationUpdate</c>): from its <paramref name="forward"/> and <paramref name="side"/> speeds (along its facing, and to its
    /// right), it starts when |side| > <paramref name="on"/> x |forward| and stops when |forward| > <paramref name="off"/> x |side|, at most once per
    /// <see cref="StrafeHoldSeconds"/>; in the state its side speed (0 while it walks straighter than |forward| > 1 with |side| under 0.5) is what
    /// the side-step clip plays at.
    /// </summary>
    internal static void Strafe(CharacterAnimation a, float forward, float side, float on, float off, float dt)
    {
        a.StrafeTimer = MathF.Max(a.StrafeTimer - dt, 0);
        if (CanFlipStrafe(a, forward, side, on, off))
        {
            a.Strafing = !a.Strafing;
            a.StrafeTimer = StrafeHoldSeconds;
        }

        if (MathF.Abs(forward) > 1 && MathF.Abs(side) < 0.5f) side = 0;
        a.StrafeSpeed = a.Strafing ? side : 0;
    }

    /// <summary>
    /// Whether the side-stepping state flips this tick: the hold has run out, the fighter moves, and the ratio it leaves or enters at is crossed.
    /// </summary>
    static bool CanFlipStrafe(CharacterAnimation a, float forward, float side, float on, float off) =>
        (forward != 0 || side != 0) && a.StrafeTimer <= 0
        && (a.Strafing ? MathF.Abs(forward) > off * MathF.Abs(side) : MathF.Abs(side) > on * MathF.Abs(forward));

    /// <summary>
    /// What the combat system says about a character for its animation: the technique playing and its progress, and the last hit taken (the last
    /// finished tick's state).
    /// </summary>
    CombatView ViewOf(World world, CharacterId id, CharacterCold cold, float tickSeconds)
    {
        if (combat is null) return CombatView.None;

        var slot = combat.StateOf(id);
        var (technique, progress, playRate) = TechniqueOf(world, id, cold, tickSeconds);
        string? part = slot.HitPart >= 0 && cold.Medical is { } body && slot.HitPart < body.Parts.Count
            ? body.Parts[slot.HitPart].Template.StringId
            : null;
        return new CombatView(technique, progress, slot.HitTick, slot.HitHeavy, slot.HitBehind, part, slot.StumbleClip, slot.StumbleStart)
        {
            PlayRate = playRate
        };
    }

    /// <summary>
    /// The clip index, progress and playback speed of the technique or crossbow pose the character plays, else of a mod's move
    /// (<see cref="CombatSystem.ModMove"/>; not while carried or getting up); -1, 0 and 1 when none. <see cref="CombatSystem.ModMoveBlockOf"/> answers
    /// the same tests for mods: keep the two in step.
    /// </summary>
    (int Technique, float Progress, float PlayRate) TechniqueOf(World world, CharacterId id, CharacterCold cold, float tickSeconds)
    {
        long tick = world.Tick;
        if (combat!.Playing(id, tick) is { } playing)
        {
            float rate = combat.TechniqueSpeed(world, id, cold, playing.Technique, playing.IsAttack);
            return (Library.IndexOfTechnique(playing.Technique.StringId), playing.Progress, rate);
        }

        if (combat.RangedPoseOf(id, tick, tickSeconds) is { } pose)
        {
            var (clip, progress) = RangedClip(pose, cold);
            return (clip, progress, 1);
        }

        if (!cold.CarriedBy.IsNone || CharacterFacts.GettingUp(cold, tick)) return (-1, 0, 1);

        return combat.ModMove(world, id, tick) is { } move ? (ModMoveClip(move), move.Progress, 1) : (-1, 0, 1);
    }

    /// <summary>
    /// A mod's move's clip: its ANIMATION by name, else by string id, else its technique's; -1 when the library has none.
    /// </summary>
    int ModMoveClip(in CombatMove move)
    {
        if (move.Animation is not { } name) return Library.IndexOfTechnique(move.Technique!.StringId);

        int clip = Library.IndexOf(name);
        return clip >= 0 ? clip : Library.IndexOfRecord(name);
    }

    /// <summary>
    /// The crossbow (engine choice of clips and timing): aiming raises "aimH" (clip aimshoot) through its first half over the steady time, the shot
    /// plays the second half, the reload plays the crossbow's own "reload anim" record (else "reload 1 phase") stretched over the reload time.
    /// </summary>
    (int Technique, float Progress) RangedClip((RangedPose Pose, float Progress) pose, CharacterCold cold) => pose.Pose switch
    {
        RangedPose.Aim => (_aimClip, pose.Progress * 0.5f),
        RangedPose.Shot => (_aimClip, 0.5f + pose.Progress * 0.5f),
        _ => (ReloadClip(cold), pose.Progress),
    };

    #endregion

    #region Root motion

    /// <summary>
    /// What shortened a root-motion step (debug log, <see cref="RootClamp"/>).
    /// </summary>
    public enum RootBlock { None, Body, Wall }

    /// <summary>
    /// Debug hook: called for every root-motion step with the wanted step, the one made (both on XZ), what shortened it and whether the end point
    /// was refused as unwalkable (then nothing moved).
    /// </summary>
    public static Action<int, Vector3, Vector2, Vector2, RootBlock, bool>? RootClamp;

    /// <summary>
    /// The root motion's step against the walls.
    /// </summary>
    struct BodyBlock
    {
        /// <summary>
        /// The step (the walls cut it).
        /// </summary>
        public Vector2 Step;

        /// <summary>
        /// The moving character's footprint radius.
        /// </summary>
        public float Radius;
    }

    /// <summary>
    /// The steps <see cref="ScanRoot"/> counts: the walkable spots probed, and their steps free, slid along a wall, cut by a wall to under half,
    /// refused at the end point, and of those the ones whose unslid step would have been walkable.
    /// </summary>
    struct RootScanTally
    {
        /// <summary>
        /// The walkable spots probed.
        /// </summary>
        public int Spots;

        /// <summary>
        /// The steps made whole.
        /// </summary>
        public int Free;

        /// <summary>
        /// The steps slid along a wall, to half or more.
        /// </summary>
        public int Slid;

        /// <summary>
        /// The steps cut by a wall to under half.
        /// </summary>
        public int Halved;

        /// <summary>
        /// The steps refused at the end point.
        /// </summary>
        public int Refused;

        /// <summary>
        /// The refused steps whose unslid step would have been walkable.
        /// </summary>
        public int RefusedWouldBeFree;
    }

    /// <summary>
    /// Whether the character sits on a chair or throne the AI seated it on. Its relocating clips do not move it (engine choice): the original's sit
    /// task puts the body back on the seat's position whenever it runs (docs/game/ai-tasks.md "Sitting"), so a mod's sitting clip with
    /// <c>relocates</c> leaves the sitter there. Moved, it left the seat for the ground under the floor, the seat standing in the hole it cuts in
    /// the floor's mesh (#2024).
    /// </summary>
    static bool OnSeat(CharacterTask task, CharacterCold cold) =>
        task == CharacterTask.Rest && cold.Ai?.SitClip is not null || cold.InSomething == Locks.HeldState.Bed;

    /// <summary>
    /// Whether the ground at (x, z) is within a step of <paramref name="y"/>, so that a root-motion step ending off the mesh is not over a drop or
    /// against a rise.
    /// </summary>
    static bool GroundNear(IWalkability walk, float x, float z, float y) =>
        MathF.Abs(walk.GroundHeight(x, z, y) - y) <= Navigation.NavmeshWalkability.StandRise;

    /// <summary>
    /// Root motion: moves the character by the ground part of its relocating clips' <c>Bip01</c> track (model X and Z turned by its drawn node
    /// heading, <c>AnimationClass::update</c> <c>0x1405b6bfe</c>, <b>Verified</b>), onto the ground, unless that point is not walkable. The original
    /// moves its nav agent, so the walls of the walkable surface stop the body's circle and it slides along them (<see cref="IWalkability.Slide"/>;
    /// docs/game/pathfinding.md "Walls"). Standing bodies do not stop the step: the original's body test only pushes overlapping characters apart
    /// (<c>FUN_1401476f0</c>), which <see cref="MovementSystem"/>'s separation does (docs/game/pathfinding.md "Bodies in the way").
    /// </summary>
    internal static void Relocate(World world, int self, ref CharacterHot c, Vector2 root, CharacterAnimation? a = null)
    {
        float yaw = a is { HasDrawYaw: true } ? a.DrawYaw : c.Yaw;
        float sin = StrictMathF.Sin(yaw), cos = StrictMathF.Cos(yaw);
        var step = new Vector2(root.X * cos + root.Y * sin, -root.X * sin + root.Y * cos);
        var block = new BodyBlock { Step = step, Radius = CombatSteering.Radius(world.Characters.Cold(self)) };

        // The walls stop it as they stop the original's agent, which this move goes through: its circle slides along the first wall it meets
        // (docs/game/pathfinding.md "Walls").
        var walk = world.Walkability;
        var wanted = step;
        var moved = walk.Slide(c.Position, block.Step, block.Radius);
        float x = c.Position.X + moved.X, z = c.Position.Z + moved.Y;
        bool unwalkable = !walk.IsWalkable(x, z, c.Position.Y);
        var made = moved;
        if (unwalkable && walk.IsWalkable(c.Position.X, c.Position.Z, c.Position.Y))
            unwalkable = StepToSurface(walk, c.Position, moved, out made, out x, out z);
        // Standing where no surface is (pushed onto a mesh edge, in a hole), the end point cannot be worse: the move is made (the height follows
        // the ground at hand, StepHeight).
        else unwalkable = false;

        var blocked = made != block.Step ? RootBlock.Wall : RootBlock.None;
        RootClamp?.Invoke(self, c.Position, wanted, unwalkable ? Vector2.Zero : made, blocked, unwalkable);
        if (unwalkable) return;

        c.Position = new Vector3(x, StepHeight(walk, x, z, c.Position.Y), z);
    }

    /// <summary>
    /// The height a root-motion step ends at: the surface it stands on there, else the ground when that is within a step (bare terrain off the
    /// mesh), else its own height <paramref name="y"/>. A hole furniture cuts in a raised floor has the terrain far under it, and a step made inside
    /// it keeps the floor's height, as a walker leaving the hole does (<see cref="MovementSystem"/>'s placement; engine choice): following the ground
    /// there put the character under the floor (#2024).
    /// </summary>
    static float StepHeight(IWalkability walk, float x, float z, float y) =>
        walk.IsWalkable(x, z, y) || GroundNear(walk, x, z, y) ? walk.GroundHeight(x, z, y) : y;

    /// <summary>
    /// A root-motion step <paramref name="moved"/> from <paramref name="from"/> whose end point has no surface: the part of it that is kept
    /// (<paramref name="made"/>, ending at <paramref name="x"/>, <paramref name="z"/>); true when it is still refused.
    /// </summary>
    static bool StepToSurface(IWalkability walk, Vector3 from, Vector2 moved, out Vector2 made, out float x, out float z)
    {
        // The end point has no surface a walker can stand on (a drop, a step too high, off the mesh) where the sweep saw no wall: keep the farthest
        // part of the step that has one, instead of dropping the whole step (the original has no such test: its sweep ends where the mesh's edge
        // is).
        float lo = 0, hi = 1;
        for (int k = 0; k < 6; k++)
        {
            float mid = (lo + hi) * 0.5f;
            if (walk.IsWalkable(from.X + moved.X * mid, from.Z + moved.Y * mid, from.Y)) lo = mid;
            else hi = mid;
        }

        made = moved * lo;
        (x, z) = (from.X + made.X, from.Z + made.Y);
        bool unwalkable = lo <= 0;

        // Nothing of the step has a surface, yet the sweep saw no wall and the ground is at hand: the original has no end-point test, so the step is
        // made.
        if (unwalkable && GroundNear(walk, from.X + moved.X, from.Z + moved.Y, from.Y))
        {
            made = moved;
            (x, z) = (from.X + moved.X, from.Z + moved.Y);
            unwalkable = false;
        }

        return unwalkable;
    }

    /// <summary>
    /// Debug probe (control command <c>root-probe</c>): the root-motion step of <paramref name="length"/> units from the character's spot in
    /// <paramref name="directions"/> evenly spread headings, as <see cref="Relocate"/> would make it against the walls and the end-point test
    /// (bodies left out): one line per heading with the distance made and what stopped it.
    /// </summary>
    public static List<string> ProbeRoot(World world, CharacterId id, float length, int directions, Vector2? at = null)
    {
        var lines = new List<string>();
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot))
        {
            lines.Add("no such character");
            return lines;
        }

        var pos = table.Previous[slot].Position;
        float radius = CombatSteering.Radius(table.Cold(slot));
        var walk = world.Walkability;
        if (at is { } where) pos = new Vector3(where.X, walk.TryStand(where.X, where.Y, pos.Y, out float ay) ? ay : pos.Y, where.Y);

        lines.Add($"at {pos.X:0.0} {pos.Y:0.0} {pos.Z:0.0} radius {radius:0.0} walkable-here {walk.IsWalkable(pos.X, pos.Z, pos.Y)}");
        for (int k = 0; k < directions; k++)
        {
            float a = k * MathF.Tau / directions;
            lines.Add(ProbeHeading(walk, pos, radius, a, length));
        }

        return lines;
    }

    /// <summary>
    /// One <see cref="ProbeRoot"/> line: the step of <paramref name="length"/> from <paramref name="pos"/> at heading <paramref name="a"/>
    /// (radians).
    /// </summary>
    static string ProbeHeading(IWalkability walk, Vector3 pos, float radius, float a, float length)
    {
        var step = new Vector2(StrictMathF.Cos(a), StrictMathF.Sin(a)) * length;
        var moved = walk.Slide(pos, step, radius);
        float x = pos.X + moved.X, z = pos.Z + moved.Y;
        bool unwalkable = !walk.IsWalkable(x, z, pos.Y) && !GroundNear(walk, x, z, pos.Y);
        string why = unwalkable ? "UNWALKABLE-END" : moved != step ? "wall" : "free";
        bool stand = walk.TryStand(x, z, pos.Y, out float ey);
        string refused = unwalkable ? " -> 0 (end point refused)" : "";
        string slide = $"{a * 180 / MathF.PI,6:0} deg: slide {moved.Length():0.00}/{length:0.0}{refused} {why}";

        return $"{slide}; end any-surface {walk.IsWalkable(x, z)} stand {stand} dy {(stand ? ey - pos.Y : 0):0.0}";
    }

    /// <summary>
    /// Debug scan (control command <c>root-scan</c>): every walkable spot of a grid (<paramref name="spacing"/> apart, within
    /// <paramref name="radius"/> of the centre) is probed with 8 steps of <paramref name="length"/> as <see cref="ProbeRoot"/>; counts the steps
    /// free, slid along a wall, cut by a wall to under half, and refused at the end point, and lists the first refused ones.
    /// </summary>
    public static List<string> ScanRoot(World world, CharacterId id, float cx, float cz, float radius, float spacing, float length)
    {
        var lines = new List<string>();
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot))
        {
            lines.Add("no such character");
            return lines;
        }

        float footprint = CombatSteering.Radius(table.Cold(slot));
        var walk = world.Walkability;
        float y0 = table.Previous[slot].Position.Y;
        var tally = new RootScanTally();
        for (float dz = -radius; dz <= radius; dz += spacing)
        {
            for (float dx = -radius; dx <= radius; dx += spacing)
            {
                float x = cx + dx, z = cz + dz;
                if (!walk.TryStand(x, z, y0, out float y)) continue;

                var pos = new Vector3(x, y, z);
                if (!walk.IsWalkable(x, z, y)) continue;

                tally.Spots++;
                ScanSpot(walk, pos, footprint, length, lines, ref tally);
            }
        }

        lines.Add($"spots {tally.Spots} steps {tally.Spots * 8}: free {tally.Free}, slid-short {tally.Slid}, cut under half {tally.Halved}, "
            + $"refused {tally.Refused} (of which the unslid step would have been walkable: {tally.RefusedWouldBeFree})");
        return lines;
    }

    /// <summary>
    /// The 8 steps of one <see cref="ScanRoot"/> spot, counted into <paramref name="tally"/>; the first refused ones listed in
    /// <paramref name="lines"/>.
    /// </summary>
    static void ScanSpot(IWalkability walk, Vector3 pos, float footprint, float length, List<string> lines, ref RootScanTally tally)
    {
        float x = pos.X, y = pos.Y, z = pos.Z;
        for (int k = 0; k < 8; k++)
        {
            float a = k * MathF.Tau / 8;
            var step = new Vector2(StrictMathF.Cos(a), StrictMathF.Sin(a)) * length;
            var moved = walk.Slide(pos, step, footprint);
            bool bad = !walk.IsWalkable(x + moved.X, z + moved.Y, y) && !GroundNear(walk, x + moved.X, z + moved.Y, y);
            if (bad)
            {
                tally.Refused++;
                if (walk.IsWalkable(x + step.X, z + step.Y, y)) tally.RefusedWouldBeFree++;
                if (tally.Refused <= 12)
                    lines.Add($"refused at {x:0.0},{z:0.0} y {y:0.0} heading {a * 180 / MathF.PI:0}: slide {moved.Length():0.00} of {length:0.0}");
            }
            else if (moved == step) tally.Free++;
            else if (moved.Length() < length * 0.5f) tally.Halved++;
            else tally.Slid++;
        }
    }

    #endregion

    #region Update

    /// <summary>
    /// The share of <c>squat T</c> past which Task_Crouch sets the crouched byte (FUN_140346440, the float at 14168a25c, 0.9).
    /// </summary>
    const float CrouchSet = 0.9f;

    /// <summary>
    /// The share of <c>squat T</c> left at which Task_UnCrouch ends and sets the posture upright (FUN_140346090: progress below 0.1,
    /// <b>Verified</b>).
    /// </summary>
    const float UnCrouchDone = 0.1f;

    /// <summary>
    /// What a character's clip pick of <see cref="Update"/> depends on besides its stance: whether it is down, carried, crawling, in a bed or a cage,
    /// the technique it plays, and its task.
    /// </summary>
    readonly record struct ClipPose(bool Down, bool Carried, bool Crawling, bool InBed, bool InCage, int Technique, bool FullTechnique,
        CharacterTask Task);

    /// <summary>
    /// One tick of one character's animation (public for tests). <paramref name="speed"/> is in units per second (signed along the facing in
    /// combat). Returns how far its relocating clips moved it this tick, in model space (X, Z; Z forward), weighted by their weights.
    /// </summary>
    public Vector2 Update(CharacterAnimation a, CharacterCold cold, float speed, float dt, ulong seed, ulong key, long tick,
        List<(int Index, float Weight)>? lowerScratch = null, List<(int Index, float Weight)>? upperScratch = null, CombatView? combatView = null,
        CharacterTask task = CharacterTask.Idle, RagdollView ragdoll = default, bool approaching = false)
    {
        var fight = combatView ?? CombatView.None;
        var lower = lowerScratch ?? [];
        var upper = upperScratch ?? [];
        a.HeldIndex = -1;
        a.HeldFlat = false;
        a.HeldTime = -1;
        lower.Clear();
        upper.Clear();
        if (Library.Animal(cold.RecordId) is { } animal)
            return UpdateAnimal(a, cold, _animalPlans.Of(animal, cold.Race?.StringId ?? cold.Appearance?.Race.StringId), speed, dt, seed, key, tick,
                lower, fight, ragdoll, task);

        if (a.Rate == 0) a.Rate = cold.Appearance is { } look ? 2 - CharacterShape.MovementScaleOf(look) : 1;

        // Carrying picks the "carrying left" clips and a carried body the "being carried" ones (the ANIMATION booleans, docs/animation.md).
        bool carried = !cold.CarriedBy.IsNone;
        var stance = StanceOf(cold) with { Combat = cold.InCombat && !approaching };
        var (down, crawling) = GroundPosture(cold, carried);
        bool inBed = cold.InSomething == Locks.HeldState.Bed, inCage = cold.InSomething == Locks.HeldState.Imprisoned;

        // One held in a bed, a cage or on a pole is posed by the fixture's clip, not by a ragdoll: the fixture refuses the whole-body ragdoll
        // (RagdollSystem.Wanted), so holding the pose here would leave it flat in whatever pose the knockout left (docs/game/locks.md "Cages and
        // beds"; #733: a body put in a bed lay on the floor by it).
        if (!inCage && !inBed && HoldsForRagdoll(a, down, carried, ragdoll)) return Vector2.Zero;

        UpdateFallAndGetUp(a, down, carried, crawling, inBed, inCage, ragdoll, FirstAid.FirstAidSystem.AtTreatment(cold, task),
            cold.Medical is { StayingLow: true }, cold.Medical is { Crawling: true }, cold.GetUpWait != Combat.GetUpWait.None,
            CharacterFacts.GettingUp(cold, tick));
        int technique = TechniqueAndAction(a, cold, speed, dt, tick, down, carried, inBed, fight);
        bool fullTechnique = technique >= 0 && Library.Definitions[technique].Area == AnimationArea.All;

        var wanted = lower;
        var pose = new ClipPose(down, carried, crawling, inBed, inCage, technique, fullTechnique, task);
        int legs = 0;   // the lower movement clips at the head of the list (the phase follows them)
        float legsShare = 1;   // their share of the legs (less while a side step plays)
        PickClips(a, cold, stance, pose, speed, dt, seed, key, tick, lower, upper, ref legs, ref legsShare);

        if (technique >= 0)
        {
            // An attack or a dodge is the whole body; a block the upper body over the legs' clips.
            if (fullTechnique) wanted.Clear();

            wanted.Add((technique, 1));
        }

        if (!carried && (!down || inBed || inCage)) AddArmOverlay(a, cold, stance, crawling, inCage, speed, wanted);

        var (lift, liftTime) = PickLift(a, cold, task, down, carried, wanted, ref legs);

        if (Rigs is not null) DropUnplayable(a, cold, wanted, ref legs);

        var root = Settle(a, wanted, legs, lift, liftTime, technique, fight, speed, dt, LengthsOf(a, cold), 1, seed, key, tick, legsShare);
        FinishPostures(a, cold);
        return root;
    }

    /// <summary>
    /// Starts the hit reaction the combat system picked, and ends or advances the action that plays; returns the technique to play (-1 for none).
    /// </summary>
    int TechniqueAndAction(CharacterAnimation a, CharacterCold cold, float speed, float dt, long tick, bool down, bool carried, bool inBed,
        in CombatView fight)
    {
        // The hit reaction the combat system picked (it holds the character helpless for the clip's length; see ChooseStumble).
        if (!down && !carried && !inBed && fight.StumbleClip >= 0 && fight.StumbleStart > a.SeenHit && Plays(a, cold, fight.StumbleClip))
        {
            a.SeenHit = fight.StumbleStart;
            StartAction(a, fight.StumbleClip, true);
        }

        int technique = down || carried || inBed ? -1 : fight.Technique;   // a carried or bed-held body plays nothing but its held pose

        // A blow or block its body has no clip for leaves it in its stance, not the binding pose.
        if (technique >= 0 && !Plays(a, cold, technique)) technique = -1;

        // A technique cuts a reaction or getting up short, and so does walking off (except a hit reaction, which moves the character itself, and a
        // get-up whose hold is still running, where residual smoothed speed from crawling must not cancel the clip on frame 0); a stumble the combat
        // system ended with a won break-out fades out (FUN_140609290 -> FUN_1405b36f0, docs/game/combat.md "Hit reactions").
        bool gettingUp = a.Action == _getUp && CharacterFacts.GettingUp(cold, tick);
        bool cutsAction = technique >= 0 || MathF.Abs(speed) >= MovingSpeed && !a.ActionIsStumble && !gettingUp
            || a.ActionIsStumble && fight.StumbleClip < 0;
        if (a.Action >= 0 && !down && cutsAction) a.Action = -1;

        if (a.Action >= 0)
        {
            var d = Library.Definitions[a.Action];
            a.ActionTime += dt * (d.PlaySpeed > 0 ? d.PlaySpeed : 1);
            bool fallWithoutLying = down && a.Action == _fall && LyingClip < 0;
            if (a.ActionTime >= Lengths.Of(d.Clip) * (a.Action == _getUp ? GetUpEnd : 1) && !fallWithoutLying) a.Action = -1;
        }

        return technique;
    }

    /// <summary>
    /// The clips the character's state plays (<paramref name="lower"/> is the wanted list): its action, a carried or downed body's pose, a caged
    /// one's, swimming, crawling, else its gait (<see cref="PickGait"/>).
    /// </summary>
    void PickClips(CharacterAnimation a, CharacterCold cold, in AnimationStance stance, in ClipPose pose, float speed, float dt, ulong seed,
        ulong key, long tick, List<(int Index, float Weight)> lower, List<(int Index, float Weight)> upper, ref int legs, ref float legsShare,
        AnimationIntent? remote = null)
    {
        var wanted = lower;
        int technique = pose.Technique;
        if (a.Action >= 0) wanted.Add((a.Action, 1));

        // A carried body, awake or not: the attach (FUN_1405ced90) plays "carry me" by name as the character's action, and the update then plays that
        // action alone (FUN_140520500, docs/game/carry-loot.md "A carried body"), so no movement, idle or technique pick runs.
        else if (pose.Carried && CarriedClip >= 0)
        {
            wanted.Add((CarriedClip, 1));
            a.Idle = -1;
        }
        else if (pose.Down)
        {
            PickDown(a, cold, pose.InBed, pose.InCage, tick, wanted, remote);
        }

        // Awake in a bed (sleeping, idle, or attacked while stuck in bed, #3692): always keep the bed's lying clip regardless of task.
        else if (pose.InBed && PickBed(a, cold, pose.Task, tick, outCold: pose.Task != CharacterTask.Sleep, wanted, remote))
        {
        }

        // Picking its cage's lock from inside: the cage's `animation lockpick`, else `medic` (FUN_140520bc0, Verified: the Prisoner Cage names none),
        // at the picking rate (#359).
        else if (pose.InCage && technique < 0 && remote is null && Picking(cold, tick)
            && HeldClip(pose.Task, cold, tick) is >= 0 and var picking)
        {
            (a.HeldIndex, a.HeldRate) = (picking, cold.PickWork.Rate);
            ModTiming(a, cold, picking, tick, LengthsOf(a, cold));
            wanted.Add((picking, 1));
            a.Idle = -1;
        }

        // Awake in a cage: its `animation dazed` with a leg down (engine reading of the original's dazed test), else its `animation` (the Cage's
        // stand 1).
        else if (pose.InCage && technique < 0 && remote is null && (pose.Crawling ? cold.CageClips.Dazed : cold.CageClips.Idle) is { } cageClip
            && SitClipOf(cageClip) is >= 0 and var caged)
        {
            wanted.Add((caged, 1));
            a.Idle = -1;
        }
        else if (pose.InCage && technique < 0 && remote is { HeldClip: >= 0 })
        {
            ApplyRemoteHeld(a, remote);
            wanted.Add((remote.HeldClip, 1));
            a.Idle = -1;
        }

        // In deep water a race that swims plays its swimming clips (category 4), the ordinary ones where none fits. One with a leg down swims
        // too: the category decides before the crawl, and the movement filter reads no posture (FUN_140520500, FUN_14051d660).
        else if (!pose.FullTechnique && technique < 0 && !pose.Carried
            && (remote is not null ? remote.WaterState == 3 && remote.Has(AnimationIntentFlags.Swims) : cold is { WaterState: 3, Race.Swims: true })
            && Swim(a, stance with { Prone = false }, speed, lower))
        {
        }

        // A character with a leg down crawls: the grounded clips (category 5), whose lower layer is the whole body as no upper clip plays over it.
        // In a bed it lies as any sleeper does (#391).
        else if (!pose.FullTechnique && pose.Crawling && !pose.InBed && Crawl(a, stance, speed, pose.Task, cold, dt, seed, key, tick, lower, out legs, remote))
        {
        }
        else if (!pose.FullTechnique)
        {
            PickGait(a, cold, stance, technique, pose.Task, speed, dt, seed, key, tick, lower, upper, ref legs, ref legsShare, remote);
        }
    }

    /// <summary>
    /// A downed body's pose: in a bed its clip (the sleeper's), so it lies where a sleeper lies; out cold in a cage its <c>animation KO</c>; else
    /// the lying clip.
    /// </summary>
    void PickDown(CharacterAnimation a, CharacterCold cold, bool inBed, bool inCage, long tick, List<(int Index, float Weight)> wanted,
        AnimationIntent? remote = null)
    {
        if (remote is not null)
        {
            if (remote.HeldClip >= 0)
            {
                wanted.Add((remote.HeldClip, 1));
                ApplyRemoteHeld(a, remote);
            }
            else if (LyingClip >= 0)
            {
                wanted.Add((LyingClip, 1));
            }

            a.Idle = -1;
            return;
        }

        // Down in a bed: its clip (the sleeper's), so it lies where a sleeper lies.
        if (inBed && PickBed(a, cold, CharacterTask.Sleep, tick, outCold: true, wanted))
            return;

        // Out cold in a cage: its `animation KO` (the Cage's foetal; the out-of-combat pick @ 140520500, docs/animation.md "In a bed or a cage").
        else if (inCage && cold.CageClips.Ko is { } ko && SitClipOf(ko) is >= 0 and var foetal)
        {
            wanted.Add((foetal, 1));
        }
        else if (LyingClip >= 0)
        {
            wanted.Add((LyingClip, 1));
        }

        a.Idle = -1;
    }

    /// <summary>
    /// Plays the bed's lying clip for a character held in a bed (down or awake, any task, #3692); returns false when no bed clip is available.
    /// </summary>
    bool PickBed(CharacterAnimation a, CharacterCold cold, CharacterTask task, long tick, bool outCold, List<(int Index, float Weight)> wanted,
        AnimationIntent? remote = null)
    {
        if (remote is not null)
        {
            if (remote.HeldClip < 0) return false;

            wanted.Add((remote.HeldClip, 1));
            ApplyRemoteHeld(a, remote);
            a.Idle = -1;
            return true;
        }

        if (HeldClip(CharacterTask.Sleep, cold, tick) is not (>= 0 and var lain)) return false;

        wanted.Add((lain, 1));
        if (cold.LeavingBed) (a.HeldIndex, a.HeldRate, a.HeldFlat) = (lain, -1, false);   // Task_GetOutOfBed plays the bed clip backwards
        else if (outCold)
        {
            (a.HeldIndex, a.HeldRate, a.HeldFlat) = (lain, BedRate, true);
            var lengths = LengthsOf(a, cold);
            ModTiming(a, cold, lain, tick, lengths);
            ApplyFurnitureTiming(a, cold, CharacterTask.Sleep, lain, tick, lengths, outCold: true);
        }
        else
        {
            (a.HeldIndex, a.HeldRate, a.HeldFlat) = (lain, HeldRateOf(task, cold, lain, tick), false);
            var lengths = LengthsOf(a, cold);
            ModTiming(a, cold, lain, tick, lengths);
            ApplyFurnitureTiming(a, cold, CharacterTask.Sleep, lain, tick, lengths);
        }

        a.Idle = -1;
        return true;
    }

    /// <summary>
    /// A character on its feet: its movement clips by speed (the lower ones in its combat stance or under a block too, with the side step), and
    /// over them its upper movement or guard; standing, its held clip or an idle.
    /// </summary>
    void PickGait(CharacterAnimation a, CharacterCold cold, in AnimationStance stance, int technique, CharacterTask task, float speed, float dt,
        ulong seed, ulong key, long tick, List<(int Index, float Weight)> lower, List<(int Index, float Weight)> upper, ref int legs,
        ref float legsShare, AnimationIntent? remote = null)
    {
        var wanted = lower;
        bool moving = MathF.Abs(speed) >= MovingSpeed;

        // A block played standing outside the combat stance (a fighter held at a distance, a wait with the running flag): its upper-body clip has
        // no lower-body tracks and no idle plays under a technique, so the legs would stay in the binding pose; they take the combat footwork's
        // lower clip, as in the stance (engine choice).
        bool blockStanding = !moving && !stance.Combat && technique >= 0;
        if (moving || stance.Combat || blockStanding)
            Library.Movement(AnimationArea.Lower, speed, blockStanding ? stance with { Combat = true } : stance, lower);

        // In combat the upper body plays no movement clip: it holds the guard (the original's combat pick has no upper movement pass,
        // docs/animation.md).
        if (moving && !stance.Combat) Library.Movement(AnimationArea.Upper, speed, stance, upper);

        moving = moving && (lower.Count > 0 || upper.Count > 0);
        if (!moving && !((stance.Combat || blockStanding) && lower.Count > 0)) lower.Clear();

        legs = lower.Count;
        if (stance.Combat) SideStep(a, stance, speed, lower, legs, ref legsShare);

        if (moving)
        {
            wanted.AddRange(upper);
            if (stance.Combat && technique < 0 && Library.CombatGuard(stance, speed) is >= 0 and var guard)
            {
                wanted.Add((guard, 1));
                a.Idle = -1;
            }
        }
        else if (technique < 0 && remote is not null && remote.HeldClip >= 0)
        {
            ApplyRemoteHeld(a, remote);
            wanted.Add((remote.HeldClip, 1));
            a.Idle = -1;
        }
        else if (technique < 0 && remote is null && HeldClip(task, cold, tick) is >= 0 and var held)
        {
            if (task == CharacterTask.Sleep && cold.InSomething == Locks.HeldState.Bed && !Plays(a, cold, held)
                && LyingClip >= 0 && Plays(a, cold, LyingClip))
                held = LyingClip;

            a.HeldIndex = held;
            a.HeldRate = HeldRateOf(task, cold, held, tick);
            if (held == DismantlingClip && Swinging(cold, tick)) a.HeldTime = SwingTime(cold, Library.Definitions[held].PlaySpeed);
            var lengths = LengthsOf(a, cold);
            if (!cold.LeavingBed) ModTiming(a, cold, held, tick, lengths);
            ApplyFurnitureTiming(a, cold, task, held, tick, lengths);

            wanted.Add((held, 1));
            a.Idle = -1;
        }
        else if (technique < 0)
        {
            PickIdle(a, cold, stance, speed, dt, seed, key, tick, lower, wanted);
            if (!stance.Combat) AddBreathing(seed, wanted);
        }
    }

    /// <summary>
    /// Side-stepping: the side-step clip takes |side| / (|side| + |forward|) of the legs from the walking clips (none while both together are under
    /// 1: standing).
    /// </summary>
    void SideStep(CharacterAnimation a, in AnimationStance stance, float speed, List<(int Index, float Weight)> lower, int legs, ref float legsShare)
    {
        float side = MathF.Abs(a.StrafeSpeed), ahead = MathF.Abs(speed);
        a.StrafeShare = side + ahead > 1 ? side / (side + ahead) : 0;
        if (a.StrafeShare > 0 && Library.Strafe(stance) is >= 0 and var strafe)
        {
            legsShare = 1 - a.StrafeShare;
            for (int k = 0; k < legs; k++)
                lower[k] = (lower[k].Index, lower[k].Weight * legsShare);

            lower.Add((strafe, a.StrafeShare));
        }
    }

    /// <summary>
    /// A character standing with no technique and no held clip: its own idle stance, its guard in the combat stance, else a random idle.
    /// </summary>
    void PickIdle(CharacterAnimation a, CharacterCold cold, in AnimationStance stance, float speed, float dt, ulong seed, ulong key, long tick,
        List<(int Index, float Weight)> lower, List<(int Index, float Weight)> wanted)
    {
        // A carrier standing: a whole-body idle as if it carried nothing, with the carrying arm pose (stand carrying left) over it (engine
        // choice: the data has no whole-body carrying idle).
        bool carrying = stance.CarryingLeft || stance.CarryingRight;
        var standing = carrying ? stance with { CarryingLeft = false, CarryingRight = false } : stance;

        // A human plays its own idle stance whenever that fits, the random idles only otherwise (the original's idle pick, docs/animation.md
        // "Idle stance").
        if (lower.Count == 0 && OwnStance(cold) is >= 0 and var own && Library.Definitions[own].FitsAsStance(standing))
        {
            (a.Idle, a.IdleLeft) = (own, 0);
            wanted.Add((own, 1));
        }
        else if (stance.Combat && lower.Count > 0)
        {
            if (Library.CombatGuard(standing, speed) is >= 0 and var guard) wanted.Add((guard, 1));

            a.Idle = -1;
        }
        else
        {
            StandingIdle(a, standing, lower.Count > 0, dt, seed, key, tick, wanted);
        }
    }

    /// <summary>
    /// A carrier (FUN_140520000, the arm overlay update every frame): the carrying arm's overlay clip whatever else plays, a technique included
    /// (docs/animation.md "A carrier"). A character that carries nothing holds its hurt parts (FUN_140520000 -> FUN_14051fe60, docs/animation.md
    /// "Injury holds"): in any state whose pick leaves the animation category at 0, that is the combat stance too (FUN_140520500 returns before it sets
    /// 4 or 5); a sleeper in a bed does too, as in the game, and a prisoner (<paramref name="inCage"/>) unless <see cref="World.PrisonPoseFix"/>.
    /// </summary>
    void AddArmOverlay(CharacterAnimation a, CharacterCold cold, in AnimationStance stance, bool crawling, bool inCage, float speed,
        List<(int Index, float Weight)> wanted, AnimationIntent? remote = null)
    {
        bool swims = remote is not null ? remote.WaterState == 3 && remote.Has(AnimationIntentFlags.Swims) : cold is { WaterState: 3, Race.Swims: true };
        bool armsFree = !stance.CarryingLeft && !stance.CarryingRight;
        bool category0 = stance.Combat || !crawling && !swims;
        bool holds = armsFree && category0 && speed <= PainHoldMaxSpeed && !(inCage && _prisonPoseFix);
        if (stance.CarryingLeft && CarryArmClip >= 0)
        {
            wanted.Add((CarryArmClip, 1));
        }
        else if (holds && (remote is not null ? remote.PainClip : PainHold(a, cold, stance, wanted)) is >= 0 and var hold)
        {
            wanted.Add((hold, 1));
        }
    }

    /// <summary>
    /// Lifting or putting down (the carry system's timing): the whole-body lift clip, forwards for a pick-up, backwards from its end for a
    /// put-down; or a stealth knock-out swing, the whole-body knockout clip at x1.2. The clip (-1 for none) and its time.
    /// </summary>
    (int Lift, float LiftTime) PickLift(CharacterAnimation a, CharacterCold cold, CharacterTask task, bool down, bool carried,
        List<(int Index, float Weight)> wanted, ref int legs)
    {
        int lift = -1;
        float liftTime = 0;
        if (!down && !carried && LiftClip >= 0 && cold.LiftTime >= 0 && task is CharacterTask.PickUp or CharacterTask.PutDown)
        {
            var liftDefinition = Library.Definitions[LiftClip];
            float length = Lengths.Of(liftDefinition.Clip);
            lift = LiftClip;
            float playSpeed = liftDefinition.PlaySpeed > 0 ? liftDefinition.PlaySpeed : 1;
            float played = cold.LiftTime * playSpeed;   // the record's play speed (2)
            liftTime = task == CharacterTask.PickUp ? MathF.Min(played, length) : MathF.Max(length - played, 0);
            wanted.Clear();
            wanted.Add((lift, 1));
            legs = 0;   // the lift is the whole body: no walking clips left to synch
            a.Idle = -1;
        }

        // A stealth knock-out swing (the carry system's timing): the whole-body knockout clip at x1.2.
        else if (!down && !carried && KnockoutClip >= 0 && cold.LiftTime >= 0 && task == CharacterTask.StealthKo)
        {
            lift = KnockoutClip;
            liftTime = MathF.Min(cold.LiftTime * Carrying.CarrySystem.KnockoutPlaySpeed, Lengths.Of(Library.Definitions[KnockoutClip].Clip));
            wanted.Clear();
            wanted.Add((lift, 1));
            legs = 0;   // the lift is the whole body: no walking clips left to synch
            a.Idle = -1;
        }

        if (lift >= 0) (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime) = (-1, 1, false, -1);
        return (lift, liftTime);
    }

    /// <summary>
    /// Ends the posture changes whose clips are done: standing up, crouching, leaving a bed; the end of the task that crouched calls the stance
    /// setter with (0, 0).
    /// </summary>
    void FinishPostures(CharacterAnimation a, CharacterCold cold)
    {
        if (cold.StandingUp) FinishStandUp(a, cold, moving: a.HeldIndex < 0);
        else if (CrouchGoal(cold) != 0) FinishCrouch(a, cold, CrouchGoal(cold));

        // The end of the task that crouched calls the stance setter with (0, 0).
        else if (cold.Crouched && cold.Ai is not null) cold.Crouched = false;

        if (cold.LeavingBed && !cold.BedExitDone) FinishBedExit(a, cold);
    }

    /// <summary>
    /// Takes the clips the character's skeleton lacks out of <paramref name="wanted"/>, and out of its synched count <paramref name="legs"/>.
    /// </summary>
    void DropUnplayable(CharacterAnimation a, CharacterCold cold, List<(int Index, float Weight)> wanted, ref int legs)
    {
        for (int k = wanted.Count - 1; k >= 0; k--)
        {
            if (Plays(a, cold, wanted[k].Index)) continue;

            if (wanted[k].Index == a.HeldIndex) a.HeldIndex = -1;
            wanted.RemoveAt(k);
            if (k < legs) legs--;
        }
    }

    /// <summary>
    /// Copies the remote held-clip fields from <paramref name="remote"/> onto <paramref name="a"/>.
    /// </summary>
    static void ApplyRemoteHeld(CharacterAnimation a, AnimationIntent remote) =>
        (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime) = (remote.HeldClip, remote.HeldRate,
            remote.Has(AnimationIntentFlags.HeldFlat), remote.HeldTime);

    /// <summary>
    /// A supported passenger plays the seat clip on both the full and proxy animation paths.
    /// </summary>
    static (bool Down, bool Crawling) GroundPosture(CharacterCold cold, bool carried) =>
        cold.ModHold is { Seated: true }
            ? (false, false)
            : (cold.Medical is { Incapacitated: true }, !carried && cold.Medical is { Prone: true });

    /// <summary>
    /// The clip index of the character's current <see cref="Carriers.ModClip"/> (-1: none, not current, or not in the animation library).
    /// </summary>
    int ModHeld(CharacterCold cold, long tick) =>
        cold.ModClip is { Name.Length: > 0 } mod && mod.IsCurrent(tick) && SitClipOf(mod.Name) is >= 0 and var held ? held : -1;

    /// <summary>
    /// Whether the character is actively holding its current <see cref="Carriers.ModClip"/> at <paramref name="tick"/> (both local and proxy paths).
    /// </summary>
    internal bool PlayingModClip(CharacterCold cold, long tick) =>
        cold.Animation is { HeldIndex: >= 0 } a && ModHeld(cold, tick) == a.HeldIndex;

    /// <summary>
    /// Applies a current <see cref="Carriers.ModClip"/>'s own rate and shared start clock to <paramref name="a"/> when <paramref name="held"/> is
    /// that clip. Shared by the local update and the server animation proxy so single-player and multiplayer clients stay in step.
    /// </summary>
    void ModTiming(CharacterAnimation a, CharacterCold cold, int held, long tick, AnimationLengths lengths)
    {
        if (held < 0 || ModHeld(cold, tick) != held) return;

        var mod = cold.ModClip!.Value;
        if (mod.Rate is { } rate)
            (a.HeldRate, a.HeldFlat) = (float.IsFinite(rate) && rate > 0 ? rate : 0, true);
        if (mod.Start is { } start)
            a.HeldTime = TimeFrom(held, start, tick, a.HeldRate, a.HeldFlat, lengths);
    }

    /// <summary>
    /// Computes the clip time in seconds for a held clip started at tick <paramref name="start"/> at <paramref name="tick"/>, in 64-bit precision
    /// before wrapping or clamping to the clip's length so long-running worlds never lose single-tick precision.
    /// </summary>
    internal float TimeFrom(int held, long start, long tick, float rate, bool flat, AnimationLengths lengths)
    {
        var def = Library.Definitions[held];
        float length = lengths.Of(def.Clip);
        if (length <= 0) return 0;

        double baseSpeed = def.PlaySpeed > 0 ? def.PlaySpeed : def.Technique || def.IsAction ? 1 : 0;
        double effectiveRate = flat ? rate : baseSpeed * rate;
        if (!double.IsFinite(effectiveRate) || effectiveRate <= 0) return 0;

        double delta = tick > start ? (double)tick - start : 0;
        double seconds = delta * _tickSeconds * effectiveRate;
        if (def.Loop)
        {
            double wrapped = seconds % length;
            if (wrapped < 0) wrapped += length;
            return (float)wrapped;
        }

        return (float)Math.Min(seconds, length * 0.999);
    }

    /// <summary>
    /// The play speed factor of the held clip the character plays: -1 when it stands up from a crouch (the crouch clip backwards), the crouch goal's
    /// direction on the crouch clip, the lock picker's rate while it picks, the operating rate at a machine or on a seat, else 1.
    /// </summary>
    float HeldRateOf(CharacterTask task, CharacterCold cold, int held, long tick)
    {
        if (cold.LeavingBed && task == CharacterTask.Sleep) return -1;
        if (cold.StandingUp && held == SquatClip) return -1;
        if (held == SquatClip && CrouchGoal(cold) != 0) return CrouchGoal(cold);
        if (Picking(cold, tick)) return cold.PickWork.Rate;

        bool seated = task == CharacterTask.Rest && cold.Ai?.SitClip is not null;
        return task == CharacterTask.Operate || seated ? OperateRateOf(task, cold) : 1;
    }

    /// <summary>
    /// Starts or ends the character's fall and getting-up action, from its posture and ragdoll this tick, and records the posture for the next one.
    /// <paramref name="atTreatment"/>: kneeling at a treatment, which a leg coming back up does not interrupt
    /// (<see cref="FirstAid.FirstAidSystem.AtTreatment"/>). <paramref name="waits"/>: it stands but its get-up has not started
    /// (<see cref="CharacterCold.GetUpWait"/>); then only <paramref name="gettingUp"/> starts the clip.
    /// </summary>
    void UpdateFallAndGetUp(CharacterAnimation a, bool down, bool carried, bool crawling, bool inBed,
        bool inCage, RagdollView ragdoll, bool atTreatment, bool stayingLow, bool medicalCrawling, bool waits, bool gettingUp)
    {
        // Held in a cage or on a pole, it plays the fixture's own pose whatever it was doing: a fall left over from before it was put in, or a
        // get-up, would show over it (docs/game/locks.md "Cages and beds": a captive lies in a cage or stands on a pole, and an awake one stands at
        // once).
        if (inCage || inBed) a.Action = -1;

        // A ragdoll falls instead; one in a bed lies on; one already held in a cage takes the cage's own out-cold pose (its `animation KO`) at once.
        if (down && !a.WasDown && !carried && !ragdoll.Has && !inBed && !inCage) StartAction(a, _fall, false);
        if (carried) a.Action = -1;   // held on the shoulder: no falling or getting up

        // Waking with a leg down there is nothing to get up on, and one staying low does not stand: the original's get-up ends with the bone blend
        // and the posture's idle follows (docs/game/ragdolls.md "Getting up"). Waking in a bed it lies on (engine choice); one held in a cage or on a
        // pole stands up at once, no get-up clip.
        else if (!down && a.WasDown && (crawling || inBed || inCage || stayingLow)) a.Action = -1;
        else if (!down && a.WasDown)
        {
            StartAction(a, _getUp, false);

            // Out of a ragdoll the clip waits at its first key while the bones blend into it (docs/game/ragdolls.md "Getting up").
            // ActionTime is in clip seconds (advanced by dt * playSpeed), so scale the blend wait by the clip's play speed.
            if (ragdoll.WasWhole && _getUp >= 0)
            {
                var d = Library.Definitions[_getUp];
                a.ActionTime = -Meitou.Simulation.Ragdolls.RagdollSystem.GetUpBlend * (d.PlaySpeed > 0 ? d.PlaySpeed : 1);
            }
        }

        // The leg back up or Stand Up from staying low: posture 2 or 1 ends in 0 and the posture setter queues the get-up task 65 (FUN_1405c7e20),
        // which plays `standing up 3` once it starts: at once, but after a standing order at the character's next AI update, if no order cleared it.
        else if ((a.WaitsToRise ? gettingUp : a.WasCrawling) && !waits && !down && !carried && !inBed && !inCage && !atTreatment
                 && !medicalCrawling && !crawling)
            StartAction(a, _getUp, false);

        a.WaitsToRise = waits;
        a.WasDown = down;
        a.WasCrawling = medicalCrawling || stayingLow;
    }

    /// <summary>
    /// Task_GetOutOfBed leaves when the bed clip played backwards is under 0.1 of its length (FUN_140348480, DAT_14168a318); a character with no clip
    /// playing leaves at once.
    /// </summary>
    static void FinishBedExit(CharacterAnimation a, CharacterCold cold)
    {
        if (a.HeldIndex < 0 || a.HeldRate >= 0)
        {
            cold.BedExitDone = true;
            return;
        }

        for (int k = 0; k < a.Count; k++)
            if (a.Layers[k].Definition == a.HeldIndex && a.Layers[k].Length > 0
                && a.Layers[k].Time < UnCrouchDone * a.Layers[k].Length)
                cold.BedExitDone = true;
    }

    /// <summary>
    /// The clip direction of a crouch goal the character runs: 1 for CROUCH (27), -1 for STAND_UP (28), 0 for any other.
    /// </summary>
    static int CrouchGoal(CharacterCold cold) =>
        cold.Ai is { Behaviour: Ai.AiBehaviour.Crouch, Goal: { } goal } ? goal.Task.Type == Data.Gameplay.Ai.TaskType.Crouch ? 1 : -1 : 0;

    /// <summary>
    /// Task_Crouch (<paramref name="direction"/> 1) sets the animation class's crouched byte once <c>squat T</c> has passed <see cref="CrouchSet"/>;
    /// Task_UnCrouch (-1) clears it once the clip played backwards is under <see cref="UnCrouchDone"/> (FUN_140346090). The byte is never set
    /// together with prone (<see cref="StanceOf"/>).
    /// </summary>
    void FinishCrouch(CharacterAnimation a, CharacterCold cold, int direction)
    {
        for (int k = 0; k < a.Count; k++)
        {
            ref var layer = ref a.Layers[k];
            if (layer.Definition != SquatClip || layer.Length <= 0) continue;

            if (direction > 0 && layer.Time > CrouchSet * layer.Length) cold.Crouched = true;
            else if (direction < 0 && layer.Time < UnCrouchDone * layer.Length) cold.Crouched = false;
        }
    }

    /// <summary>
    /// Ends the Stand Up order (task 28, Task_UnCrouch) when the crouch clip played backwards is under <see cref="UnCrouchDone"/> of its length; with
    /// no clip to play, or a character that is not holding still for it (a walker plays no held clip), at once (the old instant reset).
    /// </summary>
    void FinishStandUp(CharacterAnimation a, CharacterCold cold, bool moving)
    {
        bool done = moving || SquatClip < 0;
        if (!done)
            for (int k = 0; k < a.Count && !done; k++)
                done = a.Layers[k].Definition == SquatClip && a.Layers[k].Length > 0 && a.Layers[k].Time < UnCrouchDone * a.Layers[k].Length;

        if (!done) return;

        cold.StandingUp = false;
        if (cold.Medical is { } medical) medical.StayingLow = false;
    }

    #endregion

    #region Gaits

    /// <summary>
    /// The kneeling work clip of a crawler (<c>crawl use</c>, category 5); -1 when the data has none.
    /// </summary>
    int CrawlUseClip { get; } = library.IndexOf("crawl use");

    /// <summary>
    /// The swimming clips to play (<see cref="AnimationLibrary.SwimMovement"/> while it moves, else <see cref="AnimationLibrary.SwimIdle"/>) added to
    /// <paramref name="wanted"/>; false, with nothing added, when the data has none that fit. They are unsynched whole-body clips, so there is no
    /// walking phase to follow (engine choice; which clip the original plays, <c>FUN_1405c7fd0</c> level 3, is <b>Verified</b> only for getting up).
    /// </summary>
    bool Swim(CharacterAnimation a, in AnimationStance stance, float speed, List<(int Index, float Weight)> wanted)
    {
        if (MathF.Abs(speed) >= MovingSpeed)
        {
            Library.SwimMovement(speed, stance, wanted);
            if (wanted.Count > 0)
            {
                a.Idle = -1;
                return true;
            }
        }

        if (Library.SwimIdle(stance) is >= 0 and var idle)
        {
            wanted.Add((idle, 1));
            a.Idle = -1;
            return true;
        }

        return false;
    }

    /// <summary>
    /// The crawling clips to play added to <paramref name="wanted"/> (engine choice of the pick; the original's posture and category 5 are
    /// <b>Observed</b>): moving, <see cref="AnimationLibrary.CrawlMovement"/> (<paramref name="legs"/> its count, the synched phase follows it); else
    /// <c>crawl use</c> for the tasks that kneel to work (the original's medic clip becomes it, docs/game/locks.md), else a
    /// <see cref="AnimationLibrary.CrawlIdles"/> draw kept for its idle time. False, with nothing added, when the data has no crawl clip that fits (a
    /// weapon in the left hand).
    /// </summary>
    bool Crawl(CharacterAnimation a, in AnimationStance stance, float speed, CharacterTask task, CharacterCold cold, float dt, ulong seed, ulong key,
        long tick, List<(int Index, float Weight)> wanted, out int legs, AnimationIntent? remote = null)
    {
        legs = 0;
        if (MathF.Abs(speed) >= MovingSpeed)
        {
            Library.CrawlMovement(speed, stance, wanted);
            if (wanted.Count > 0)
            {
                a.Idle = -1;
                legs = wanted.Count;
                return true;
            }
        }

        int crawlHeld = remote is not null ? remote.HeldClip : HeldClip(task, cold, tick);
        if (crawlHeld >= 0 && (crawlHeld == CrawlUseClip || crawlHeld == TreatingClip) && CrawlUseClip >= 0)
        {
            if (remote is not null)
            {
                ApplyRemoteHeld(a, remote);
            }
            else if (crawlHeld == CrawlUseClip)
            {
                (a.HeldIndex, a.HeldRate) = (CrawlUseClip, 1);
                ModTiming(a, cold, CrawlUseClip, tick, LengthsOf(a, cold));
            }

            wanted.Add((CrawlUseClip, 1));
            a.Idle = -1;
            return true;
        }

        var idles = Library.CrawlIdles(stance);
        if (idles.Count == 0) return false;

        StandingIdle(a, idles, dt, seed, key, tick, wanted);
        return wanted.Count > 0;
    }

    #endregion

    #region Blending

    /// <summary>
    /// The layer managers' blend factors (<b>Verified</b>, <c>@ 1406216b0</c>) and the clamp of a wanted layer's play rate (<c>@ 1405b5c30</c>).
    /// </summary>
    const float LowerBlend = 2, UpperBlend = 1.25f, OverlayBlend = 1, MinPlayBlend = 0.5f, MaxPlayBlend = 10;

    /// <summary>
    /// The layers' targets from <paramref name="wanted"/>, the synched phase (from the first <paramref name="legs"/> entries), the weights faded and
    /// the times advanced, with the clip lengths of <paramref name="lengths"/>; returns the root motion of the relocating clips times
    /// <paramref name="rootScale"/>.
    /// </summary>
    Vector2 Settle(CharacterAnimation a, List<(int Index, float Weight)> wanted, int legs, int lift, float liftTime,
        int technique, in CombatView fight,
        float speed, float dt, AnimationLengths lengths, float rootScale, ulong seed, ulong key, long tick, float legsShare = 1)
    {
        a.HoldsStill = false;
        foreach (var (index, _) in wanted)
            if (Library.Definitions[index].DisablesMovement)
            {
                a.HoldsStill = true;
                break;
            }

        // Targets: what is wanted fades in, everything else out. The first clips a character ever plays start at full weight (no fade from the
        // binding pose).
        bool first = a.Count == 0;

        // A looping clip that starts on a character joins at its own point of the loop, and a character's first steps at its own phase, so a squad or
        // herd made on one tick does not idle, graze and walk in lockstep (engine choice: docs/simulation.md "Animation"). One-shot clips (actions,
        // techniques, a lift) start at their beginning.
        if (first) a.Phase = Rng.Float(Rng.Hash(seed, key, RngPurpose.Animation, (ulong)tick ^ 0x5048415345UL));

        for (int k = 0; k < a.Count; k++) a.Layers[k].Target = 0;
        foreach (var (index, weight) in wanted)
        {
            int k = Find(a, index);
            if (k < 0)
            {
                k = a.Count < CharacterAnimation.MaxLayers ? a.Count++ : Evict(a);
                if (k < 0) continue;

                var d = Library.Definitions[index];

                // A clip that never advances (the stances: play speed 0) holds its first frame, as the editor and the portraits show it.
                float start = index == a.HeldIndex && a.HeldTime >= 0
                    ? a.HeldTime
                    : d.Loop && !d.IsAction && !d.Technique && index != a.Action && index != lift && (d.PlaySpeed > 0 || d.MoveSpeed != 0)
                        ? Rng.Float(Rng.Hash(seed, key, RngPurpose.Animation, (ulong)tick ^ ((ulong)index << 32) ^ 0x4C4F4F50UL)) * lengths.Of(d.Clip)
                        : 0;
                if (index == a.HeldIndex && a.HeldRate < 0 && a.HeldTime < 0) start = lengths.Of(d.Clip) * 0.999f;   // played backwards from its end
                a.Layers[k] = new CharacterAnimation.Layer { Definition = index, Weight = first ? weight : 0, Time = start };
            }

            a.Layers[k].Target = weight;
        }

        AdvancePhase(a, wanted, legs, speed, legsShare, dt);
        return AdvanceLayers(a, lift, liftTime, technique, fight, speed, dt, lengths) * rootScale;
    }

    /// <summary>
    /// The phase advances F x v x the weighted play speed of all the lower movement candidates (synched or not), in cycles per second; the rate is
    /// written only when that blend is picked and kept otherwise (Verified, @ 14051d8e0 / @ 14051d000), so a walk fading out after a stop goes on
    /// stepping at its last rate.
    /// </summary>
    void AdvancePhase(CharacterAnimation a, List<(int Index, float Weight)> wanted, int legs, float speed, float legsShare, float dt)
    {
        if (legs > 0)
        {
            float cycles = 0;
            for (int k = 0; k < legs; k++)
            {
                var (index, weight) = wanted[k];
                cycles += weight * Library.Definitions[index].PlaySpeed;
            }

            if (legsShare is > 0 and < 1) cycles /= legsShare;   // a side step thins the walking clips, not their stride
            a.PhaseRate = a.Rate * speed * cycles;
        }

        a.Phase += a.PhaseRate * dt;
        a.Phase -= MathF.Floor(a.Phase);
    }

    /// <summary>
    /// Fades every layer towards its target, normalises the body halves' weights as Kenshi's layer managers do (<c>FUN_1405b5c30</c>), advances clip
    /// times and drops the faded-out ones; returns the root motion of the relocating layers, weighted.
    /// </summary>
    Vector2 AdvanceLayers(CharacterAnimation a, int lift, float liftTime, int technique, in CombatView fight, float speed, float dt,
        AnimationLengths lengths)
    {
        ushort wasFading = 0;
        for (int k = 0; k < a.Count; k++)
        {
            ref var layer = ref a.Layers[k];
            if (layer.Target <= 0 && layer.Weight > 0) wasFading |= (ushort)(1 << k);
            var d = Library.Definitions[layer.Definition];
            float play = layer.Definition == technique && fight.PlayRate > 0 ? fight.PlayRate : RateOf(layer.Definition, d.PlaySpeed);
            float step = BlendStep(d, play, layer.Target > 0, a.Rate, speed) * dt;
            layer.Weight = layer.Weight < layer.Target ? MathF.Min(layer.Weight + step, layer.Target) : MathF.Max(layer.Weight - step, layer.Target);
        }

        NormaliseWeights(a, wasFading);

        int kept = 0;
        var activeRoot = Vector2.Zero;
        var fadingRoot = Vector2.Zero;
        bool hasActiveRoot = false, hasFadingRoot = false;
        for (int k = 0; k < a.Count; k++)
        {
            ref var layer = ref a.Layers[k];
            var d = Library.Definitions[layer.Definition];
            float before = layer.Time;
            float length = lengths.Of(d.Clip);
            layer.Length = length;
            bool synched = d.Synchs;
            bool heldTimed = layer.Definition == a.HeldIndex && (a.HeldTime >= 0 || a.HeldFlat);
            if (layer.Definition == lift) layer.Time = liftTime;
            else if (layer.Definition == technique) layer.Time = fight.Progress * length;   // the combat system's timing: the blow lands at its frame
            // held at the start while getting up blends out of a ragdoll
            else if (layer.Definition == a.Action) layer.Time = MathF.Max(a.ActionTime, 0);
            else if (layer.Definition == a.HeldIndex && a.HeldTime >= 0) layer.Time = a.HeldTime;
            else if (layer.Target <= 0 && !RunsFading(d, synched)) layer.Time = FadingTime(d, layer, dt);
            else if (layer.Definition == a.HeldIndex && a.HeldFlat) layer.Time += dt * a.HeldRate;
            else if (d.IsStrafe)
            {
                // signed: a step the other way plays it backwards
                layer.Time = Wrap(layer.Time + dt * a.Rate * d.PlaySpeed * a.StrafeSpeed, length);
            }
            else if (synched) layer.Time = (a.Phase + d.SynchOffset - MathF.Floor(a.Phase + d.SynchOffset)) * length;
            else if (d.MoveSpeed != 0) layer.Time += dt * a.Rate * d.PlaySpeed * speed;
            else if (layer.Definition == BreathClip) layer.Time += dt * RateOf(BreathClip, d.PlaySpeed);
            else layer.Time += dt * (d.PlaySpeed > 0 ? d.PlaySpeed : d.Technique || d.IsAction ? 1 : 0) * (layer.Definition == a.HeldIndex ? a.HeldRate : 1);

            // a one-shot clip (or a held clip played backwards to exit a posture) holds its end
            bool backwardsHeld = layer.Definition == a.HeldIndex && a.HeldRate < 0;
            bool freeTimed = heldTimed || !synched && !d.IsStrafe;
            if ((!d.Loop || backwardsHeld) && freeTimed)
                layer.Time = Math.Clamp(layer.Time, 0, length * 0.999f);
            if (layer.Time > before && dt > 0) layer.Rate = (layer.Time - before) / dt;
            if (d.Relocates)
            {
                // LayerMgr::update (0x1405b635d..0x1405b6375, Verified): extracts a single relocating layer unweighted (weight 1.0), preferring an
                // active layer over a fading one.
                var delta = layer.Time > before ? lengths.Root(d.Clip, layer.Time) - lengths.Root(d.Clip, before) : Vector2.Zero;
                if (layer.Target > 0)
                {
                    if (!hasActiveRoot) (hasActiveRoot, activeRoot) = (true, delta);
                }
                else if (!hasFadingRoot) (hasFadingRoot, fadingRoot) = (true, delta);
            }

            if (d.Loop && !backwardsHeld && freeTimed) layer.Time = Wrap(layer.Time, length);
            if (layer.Weight <= 0 && layer.Target <= 0) continue;   // faded out: dropped

            a.Layers[kept++] = layer;
        }

        a.Count = kept;
        return hasActiveRoot ? activeRoot : fadingRoot;
    }

    /// <summary>
    /// Normalises the upper/whole-body manager to 1 and the lower-body manager to 1 minus the whole-body weight (<c>FUN_1405b5c30</c>, <b>Verified</b>):
    /// while fading layers remain, active layers keep their stepped weights (clamped to the cap) and fading layers scale to fill the rest, so a newly
    /// started combat clip ramps smoothly from 0 instead of snapping to <c>total - fading</c>.
    /// </summary>
    void NormaliseWeights(CharacterAnimation a, ushort wasFading)
    {
        NormaliseHalf(a, wasFading, lower: false, 1);
        float full = 0;
        for (int k = 0; k < a.Count; k++)
        {
            var d = Library.Definitions[a.Layers[k].Definition];
            if (d.Area == AnimationArea.All || d.IsAction && !d.Technique) full += a.Layers[k].Weight;
        }

        NormaliseHalf(a, wasFading, lower: true, MathF.Max(0, 1 - full));
    }

    /// <summary>
    /// Normalises one layer manager (<paramref name="lower"/>: Manager 0, else Manager 1) to <paramref name="total"/> (<c>FUN_1405b5c30</c>).
    /// </summary>
    void NormaliseHalf(CharacterAnimation a, ushort wasFading, bool lower, float total)
    {
        float wanted = 0, fading = 0;
        int fadingCount = 0;
        for (int k = 0; k < a.Count; k++)
        {
            var d = Library.Definitions[a.Layers[k].Definition];
            if (!InHalf(d, lower)) continue;
            if (a.Layers[k].Target > 0) wanted += a.Layers[k].Weight;
            else
            {
                fading += a.Layers[k].Weight;
                if ((wasFading >> k & 1) != 0) fadingCount++;
            }
        }

        if (wanted > 0)
        {
            float wantedScale = wanted > total || fadingCount == 0 ? total / wanted : 1;
            float room = MathF.Max(0, total - wanted * wantedScale);
            for (int k = 0; k < a.Count; k++)
            {
                if (!InHalf(Library.Definitions[a.Layers[k].Definition], lower)) continue;
                if (a.Layers[k].Target > 0) a.Layers[k].Weight *= wantedScale;
                else if (fadingCount > 0)
                {
                    a.Layers[k].Weight = fading > 0 ? a.Layers[k].Weight * (room / fading)
                        : (wasFading >> k & 1) != 0 ? room / fadingCount : 0;
                }
            }

            return;
        }

        if (fading <= total || fading <= 0) return;

        float down = total / fading;
        for (int k = 0; k < a.Count; k++)
            if (InHalf(Library.Definitions[a.Layers[k].Definition], lower) && a.Layers[k].Target <= 0) a.Layers[k].Weight *= down;
    }

    /// <summary>
    /// Whether <paramref name="d"/> belongs to Manager 0 (<paramref name="lower"/> true) or Manager 1 (<paramref name="lower"/> false).
    /// </summary>
    static bool InHalf(AnimationDefinition d, bool lower) =>
        lower ? d.Area == AnimationArea.Lower : d.Area is not (AnimationArea.Lower or AnimationArea.Overlay);

    /// <summary>
    /// Whether a layer fading out goes on playing (<c>FUN_1405b5c30</c>, the fading list: only a looping layer, +0x5d, advances; <b>Verified</b>).
    /// Synched and side-step clips are the looping movement clips.
    /// </summary>
    static bool RunsFading(AnimationDefinition d, bool synched) => d.Loop || synched || d.IsStrafe || d.MoveSpeed != 0;

    /// <summary>
    /// A non-looping layer's time while it fades out: frozen, except a block (+0x62, set by <c>FUN_1405b7600</c> for a block technique), which plays
    /// backwards at its rate, lowering the guard.
    /// </summary>
    static float FadingTime(AnimationDefinition d, in CharacterAnimation.Layer layer, float dt) =>
        d.Technique && d.Area == AnimationArea.Upper ? MathF.Max(0, layer.Time - layer.Rate * dt) : layer.Time;

    /// <summary>
    /// <paramref name="time"/> wrapped into 0..<paramref name="length"/>; 0 for a clip without length.
    /// </summary>
    static float Wrap(float time, float length) => length > 0 ? time - MathF.Floor(time / length) * length : 0;

    /// <summary>
    /// How fast a layer's weight moves, per second (docs/animation.md "Layer managers"): the CONSTANTS blend rate times its body half's factor (lower
    /// 2, upper and whole body 1.25, overlay 1); a wanted layer moves at that times its play rate clamped to 0.5..10, one fading out at the plain
    /// rate. <paramref name="playSpeed"/> is the layer's own play speed (the record's, or the rate its caller set).
    /// </summary>
    float BlendStep(AnimationDefinition d, float playSpeed, bool wanted, float bodyRate, float speed)
    {
        float half = d.Area switch { AnimationArea.Lower => LowerBlend, AnimationArea.Overlay => OverlayBlend, _ => UpperBlend };
        if (!wanted) return BlendRate * half;

        // The play rate in clip seconds per second (a movement clip's follows the speed); a technique, an action or a lift runs on its own clock,
        // taken as 1.
        float play = d.MoveSpeed != 0 ? bodyRate * playSpeed * speed
            : playSpeed > 0 ? playSpeed
            : d.Technique || d.IsAction ? 1 : 0;
        return BlendRate * half * Math.Clamp(play, MinPlayBlend, MaxPlayBlend);
    }

    #endregion

    #region Animals

    /// <summary>
    /// The plans of the animals' clip sets (<see cref="AnimalPlans.Of"/>).
    /// </summary>
    readonly AnimalPlans _animalPlans = new(library, lengths);

    /// <summary>
    /// One tick of an animal's animation (docs/simulation.md "Animation", animals): its own clips only. Moving, the movement clips of its list by
    /// speed (unsynched: F x <c>play speed</c> x v clip seconds per second, F = 1 / its size: the humanoid F = (2 - H) / g with H = 1 and g the
    /// size, an <b>engine reading</b>); standing (in a fight too), one of its idles; a creature technique the combat system plays, over everything;
    /// down, asleep on the ground or in a bed, its <c>gotosleep</c> once, then <c>sleep</c> (or the fall's last frame held), in a bed on the first
    /// step after a load <c>sleep</c> at once; no hit reactions (no animal
    /// record has <c>stumbles</c>); getting up it fades back to standing in its idles (its get-up clip is one of its idles, whose time the combat
    /// system holds it for, <see cref="AnimalGetUpSeconds"/>; the idle shown is drawn on its own, an engine choice). Standing in a job's clip (a
    /// spider eating a body), its own clip of that name. Root motion of an attack is scaled by the size. F and the movement clips' speeds follow the live size, so an
    /// animal that ages (or is set by <c>animalage</c>) plays slower and takes its run at a higher speed as it grows.
    /// </summary>
    Vector2 UpdateAnimal(CharacterAnimation a, CharacterCold cold, AnimalPlan plan, float speed, float dt, ulong seed, ulong key, long tick,
        List<(int Index, float Weight)> wanted, in CombatView fight, RagdollView ragdoll, CharacterTask task, AnimationIntent? remote = null,
        float remoteScale = 1, bool remoteCaged = false, bool remoteInBed = false)
    {
        float size = remote is not null ? remoteScale : cold.Medical?.ScaleK ?? 1;
        if (!(size > 0.01f)) size = 1;
        bool laid = a.Rate == 0 && plan.Lying >= 0 && (remote is not null ? remoteInBed : LiesInBed(cold));
        a.Rate = 1 / size;
        bool carried = !cold.CarriedBy.IsNone;
        bool down = remote is not null ? remote.Has(AnimationIntentFlags.Down) : cold.Medical?.Incapacitated ?? false;
        bool caged = remote is not null ? remoteCaged : cold.InSomething == Locks.HeldState.Imprisoned;

        bool sleeping = remote is not null ? !carried && remote.Has(AnimationIntentFlags.AnimalSleeping) : AnimalSleeps(cold, task);
        bool lies = down || sleeping;

        // Held in a cage or on a pole, an animal is left as it is: the original shows a still frame there, no idle and no fall
        // (docs/game/locks.md "Cages and beds"). With the fix it stands in its idles, or lies down at once while down (the fixture refuses the
        // ragdoll).
        if (caged && !_cagedAnimalFix) return Vector2.Zero;
        if (!caged && HoldsForRagdoll(a, down, carried, ragdoll)) return Vector2.Zero;
        if (lies && !a.WasDown && !carried && !ragdoll.Has && !caged && !laid) StartAction(a, plan.Fall, false);
        if (carried || !lies || caged) a.Action = -1;   // the fall is an animal's only one-shot clip
        a.WasDown = lies;
        if (caged) speed = 0;
        int technique = down || caged ? -1 : fight.Technique;
        if (a.Action >= 0)
        {
            var d = Library.Definitions[a.Action];
            a.ActionTime += dt * (d.PlaySpeed > 0 ? d.PlaySpeed : 1);
            if (a.ActionTime >= plan.Lengths.Of(d.Clip) && plan.Lying >= 0) a.Action = -1;   // without a lying clip the fall's last frame is held
        }
        wanted.Clear();
        float v = MathF.Abs(speed);
        if (a.Action >= 0) wanted.Add((a.Action, 1));
        else if (lies && plan.Lying >= 0 && (down || technique < 0))
        {
            wanted.Add((plan.Lying, 1));
            a.Idle = -1;
        }
        else if (technique >= 0) wanted.Add((technique, 1));
        else if (!down && remote is { HeldClip: >= 0 })
        {
            wanted.Add((remote.HeldClip, 1));
            if (remote.HeldTime >= 0) (a.HeldIndex, a.HeldTime) = (remote.HeldClip, remote.HeldTime);
            a.Idle = -1;
        }
        else if (!down && remote is null && AnimalSwing(cold, tick) is { Clip: >= 0 } swing)
        {
            // Bashing a door: its attack technique's clip, timed by the swing (Task_BashDoor, FUN_140348c10, Verified).
            wanted.Add((swing.Clip, 1));
            (a.HeldIndex, a.HeldTime) = (swing.Clip, SwingTime(cold, swing.Rate));
            a.Idle = -1;
        }
        else if (!down && remote is null && JobClip(cold, plan, task) is >= 0 and var job)
        {
            wanted.Add((job, 1));
            a.Idle = -1;
        }
        else
        {
            // Down without any lying clip (the crab, the robot spiders, gorillos: their skeletons have none) it stays in its idle rather than the
            // binding pose.
            if (v >= MovingSpeed && !down) Library.Movement(plan.Movement, v, size, wanted);
            if (wanted.Count == 0)
            {
                bool fresh = a.Idle < 0 || a.IdleLeft <= 0;
                StandingIdle(a, plan.Idles, dt, seed, key, tick, wanted);
                // A one-shot idle (the bonedog's "idle noloop", 2.5 s) is held only for its own length, not the record's 10 to 40 s idle time (engine
                // choice).
                if (fresh && a.Idle >= 0 && Library.Definitions[a.Idle] is { Loop: false } once)
                    a.IdleLeft = MathF.Min(a.IdleLeft, plan.Lengths.Of(once.Clip) / MathF.Max(once.PlaySpeed, 0.01f));
            }
            else a.Idle = -1;
        }
        return Settle(a, wanted, 0, -1, 0, technique, fight, v, dt, plan.Lengths, 1, seed, key, tick);
    }

    /// <summary>
    /// Whether an animal lies as a downed one does, its fall once and then its lying clip: asleep on the ground (Task_SleepOnFloor names the
    /// <c>sleeponfloor</c> records, <c>FUN_140348170</c>, Verified; a Skimmer's is its burrowed sleep) or in a bed (#4419). A bedroll's own clip is
    /// <c>sleeponfloor</c> too; a raised bed's <c>sleepinbed</c> no animal has, so it lies in one the same way (engine choice).
    /// </summary>
    static bool AnimalSleeps(CharacterCold cold, CharacterTask task) =>
        cold.CarriedBy.IsNone && (LiesInBed(cold) || task == CharacterTask.Rest && cold.Ai?.Behaviour == Ai.AiBehaviour.Sleep);

    /// <summary>
    /// Whether the character is in a bed and not on its way out.
    /// </summary>
    static bool LiesInBed(CharacterCold cold) => cold is { InSomething: Locks.HeldState.Bed, LeavingBed: false };

    /// <summary>
    /// The animal's own clip for the job clip it stands in (<see cref="CharacterCold.ActionClip"/>, Task_EatPrisoner's <c>eat</c>): the library's
    /// clip of that name is a humanoid ANIMATION, which an animal skeleton cannot play. -1: none.
    /// </summary>
    static int JobClip(CharacterCold cold, AnimalPlan plan, CharacterTask task) =>
        task == CharacterTask.Idle && cold.ActionClip is { } act ? plan.Action(act) : -1;

    #endregion

    #region Pain holds and idles

    /// <summary>
    /// The forward speed over which the injury hold is not played (<c>FUN_140520000</c>: the constant at <c>141683170</c>).
    /// </summary>
    const float PainHoldMaxSpeed = 50;

    /// <summary>
    /// The world's <see cref="World.TickSeconds"/>, read each tick (a world's default for an <see cref="Update"/> outside a world): a
    /// <see cref="Carriers.ModClip.Start"/>'s clock.
    /// </summary>
    float _tickSeconds = 1f / 30;

    /// <summary>
    /// The world's <see cref="World.PrisonPoseFix"/>, read each tick (true for an <see cref="Update"/> outside a world: tests, the title battle).
    /// </summary>
    bool _prisonPoseFix = true;

    /// <summary>
    /// The world's <see cref="World.CagedAnimalFix"/>, read each tick (true for an <see cref="Update"/> outside a world).
    /// </summary>
    bool _cagedAnimalFix = true;

    /// <summary>
    /// The breathing overlay every standing human plays (<c>breathing noarms</c>: spine, neck and head only; <b>Verified</b>,
    /// <c>AnimationClassHuman</c> slot 32 <c>FUN_14051e150</c>, docs/animation.md "Breathing"); -1 when the data has none.
    /// </summary>
    int BreathClip { get; } = library.IndexOf("breathing noarms");

    /// <summary>
    /// The breathing layer's target weight (<c>FUN_14051e150</c>: 1.0 x 0.5).
    /// </summary>
    const float BreathWeight = 0.5f;

    /// <summary>
    /// The breathing layer's play rate is <see cref="BreathRateMin"/> plus up to <see cref="BreathRateSpread"/>, drawn once (<c>FUN_14051e150</c>).
    /// </summary>
    const float BreathRateMin = 0.35f, BreathRateSpread = 0.1f;

    /// <summary>
    /// The breathing layer's play rate in this world, drawn from its seed on the first update (0 until then).
    /// </summary>
    float _breathRate;

    /// <summary>
    /// The hurt-part hold the character plays now (<c>FUN_14064a100</c> builds the list, <c>FUN_140520000</c> and <c>FUN_14051fe60</c> pick;
    /// <b>Verified</b>, docs/animation.md "Injury holds"): the parts whose health fraction is under their <c>pain anim</c> threshold per cent, the
    /// lowest fraction first; the first whose record the free arms allow wins: a record that uses the left arm plays as is when the left arm is free
    /// and works, else as its <c>-R</c> mirror when the right arm is; a record that uses the right arm needs it free. An arm is busy while a hand
    /// holds a weapon or a layer of the upper / whole-body manager, a fading one too, uses it: a technique's layer uses both. -1: none.
    /// </summary>
    int PainHold(CharacterAnimation a, CharacterCold cold, in AnimationStance stance, List<(int Index, float Weight)> wanted)
    {
        if (cold.Medical is not { } medical) return -1;
        bool leftBusy = stance.Left.Holds, rightBusy = stance.Right.Holds;
        void Scan(int index, float weight)
        {
            var d = Library.Definitions[index];
            if (weight <= 0 || d.Area is not (AnimationArea.Upper or AnimationArea.All)) return;

            // A technique's layer (FUN_1405b7800) marks both arms busy whatever a record says; an ANIMATION's layer has its own two flags.
            leftBusy |= d.UsesLeftArm || d.Technique;
            rightBusy |= d.UsesRightArm || d.Technique;
        }
        foreach (var (index, weight) in wanted) Scan(index, weight);
        for (int k = 0; k < a.Count; k++) Scan(a.Layers[k].Definition, a.Layers[k].Weight);
        bool leftFree = !leftBusy && medical.ArmWorks(left: true), rightFree = !rightBusy && medical.ArmWorks(left: false);
        return PainRecord(medical, leftFree, rightFree);
    }

    /// <summary>
    /// The one way to pick the hold of a hurt part (<see cref="PainHold"/>'s rule), for the drawn character and the server's stand-in alike: the parts
    /// under their <c>pain anim</c> threshold, the lowest fraction first, and the first whose record <paramref name="leftFree"/> and <paramref
    /// name="rightFree"/> allow. -1: none.
    /// </summary>
    int PainRecord(MedicalState medical, bool leftFree, bool rightFree)
    {
        // Made only for a character with a hurt part (most have none), and no lambda over the loop's part: this runs for every character every tick.
        List<(float Fraction, string Record)>? hurt = null;
        foreach (var part in medical.PartSpan)
        {
            if (part.Template.PainAnim is not { } record) continue;
            if (!(part.Fraction < part.Template.PainThreshold * 0.01f)) continue;
            if (hurt is not null && SameFraction(hurt, part.Fraction)) continue;

            (hurt ??= []).Add((part.Fraction, record));
        }
        if (hurt is null) return -1;
        hurt.Sort(static (x, y) => x.Fraction.CompareTo(y.Fraction));
        foreach (var (_, record) in hurt)
        {
            int index = Library.IndexOfRecord(record);
            if (index < 0) continue;
            var d = Library.Definitions[index];
            if (d.UsesRightArm && !rightFree) continue;
            if (leftFree || !d.UsesLeftArm) return index;
            if (rightFree && Library.IndexOf(d.Name + "-R") is >= 0 and var mirror) return mirror;
        }
        return -1;
    }

    /// <summary>
    /// Whether a hurt part with pain fraction <paramref name="fraction"/> is already in <paramref name="hurt"/>.
    /// </summary>
    static bool SameFraction(List<(float Fraction, string Record)> hurt, float fraction)
    {
        foreach (var h in hurt)
            if (h.Fraction == fraction) return true;
        return false;
    }

    /// <summary>
    /// A standing character's idle: out of combat a whole-body idle, in combat an upper-body guard over the lower movement blend (<paramref
    /// name="legs"/>: the lower clips are already wanted), kept until its time is up and then drawn again by <c>idle chance</c>.
    /// </summary>
    void StandingIdle(CharacterAnimation a, in AnimationStance stance, bool legs, float dt, ulong seed, ulong key, long tick,
        List<(int Index, float Weight)> wanted) =>
        StandingIdle(a, legs ? Library.CombatIdles(stance) : Library.Idles(stance), dt, seed, key, tick, wanted);

    /// <summary>
    /// The idle among <paramref name="idles"/> (index, <c>idle chance</c>): kept until its time is up, then drawn again by weight.
    /// </summary>
    void StandingIdle(CharacterAnimation a, IReadOnlyList<(int Index, float Weight)> idles, float dt, ulong seed, ulong key, long tick,
        List<(int Index, float Weight)> wanted)
    {
        if (a.Idle < 0 || a.IdleLeft <= 0 || !idles.Any(x => x.Index == a.Idle))
        {
            if (idles.Count > 0)
            {
                ulong roll = Rng.Hash(seed, key, RngPurpose.Animation, (ulong)tick);
                int chosen = Drawn(idles, Rng.Float(roll));
                var d = Library.Definitions[chosen];
                a.Idle = chosen;
                a.IdleLeft = d.IdleTimeMin + Rng.Float(Rng.Mix(roll)) * Math.Max(d.IdleTimeMax - d.IdleTimeMin, 0);
                // A new idle starts from its first frame.
                for (int k = 0; k < a.Count; k++) if (a.Layers[k].Definition == chosen) a.Layers[k].Time = 0;
            }
            else a.Idle = -1;
        }
        if (a.Idle >= 0)
        {
            wanted.Add((a.Idle, 1));
            a.IdleLeft -= dt;
        }
    }

    /// <summary>
    /// The idle of <paramref name="idles"/> (index, <c>idle chance</c>) that <paramref name="roll"/> in [0, 1) draws by weight; -1 when there is none.
    /// </summary>
    static int Drawn(IReadOnlyList<(int Index, float Weight)> idles, float roll)
    {
        if (idles.Count == 0) return -1;

        float total = 0;
        foreach (var (_, w) in idles) total += w;
        float pick = roll * total;
        foreach (var (index, w) in idles)
        {
            if ((pick -= w) < 0) return index;
        }

        return idles[^1].Index;
    }

    /// <summary>
    /// A human standing out of the combat stance with no action, technique or held clip breathes: the looping breathing overlay at half weight, at
    /// the world's breathing rate (the out-of-combat pick <c>FUN_140520500</c> calls slot 32 on its standing path, docs/animation.md "Breathing").
    /// </summary>
    void AddBreathing(ulong seed, List<(int Index, float Weight)> wanted)
    {
        if (BreathClip < 0) return;
        if (_breathRate == 0)
            _breathRate = BreathRateMin + BreathRateSpread * Rng.Float(Rng.Hash(seed, 0, RngPurpose.Animation, 0x425245415448UL));

        wanted.Add((BreathClip, BreathWeight));
    }

    /// <summary>
    /// The play rate of the breathing layer, else <paramref name="rate"/>.
    /// </summary>
    float RateOf(int definition, float rate) => definition == BreathClip && _breathRate > 0 ? _breathRate : rate;

    #endregion

    #region Stumbles and stances

    /// <summary>
    /// The fraction of a stumble clip after which the stumble state ends (<c>DAT_14168db34</c>).
    /// </summary>
    public const float StumbleEnd = 0.98f;

    /// <summary>
    /// The hit reaction clip of a hit, for <see cref="CombatSystem.StumbleChooser"/> (docs/animation.md "Hit reactions", <b>Verified</b>; whether one
    /// is wanted at all, and how big, the combat system decides): one of the hit part's stumbles with that <c>big stumble</c> and <c>stumble from</c>
    /// = the side, drawn by weight with <paramref name="roll"/>; with its length in seconds at its play speed. Null when none fits.
    /// </summary>
    static (int Clip, float Seconds)? ChooseStumble(AnimationLibrary library, AnimationLengths lengths, CharacterCold cold,
        string part, bool big, int side,
        float roll)
    {
        if (library.Animal(cold.RecordId) is not null) return null;
        var candidates = new List<(int Index, float Weight)>();
        int playing = cold.Animation is { ActionIsStumble: true, Action: >= 0 } an ? an.Action : -1;
        library.Stumbles(part, big, side, StanceOf(cold), playing, candidates);
        if (candidates.Count == 0) return null;
        float total = 0;
        foreach (var (_, w) in candidates) total += w;
        float pick = roll * total;
        int chosen = candidates[^1].Index;
        foreach (var (index, w) in candidates)
        {
            if ((pick -= w) < 0)
            {
                chosen = index;
                break;
            }
        }

        var d = library.Definitions[chosen];

        // The stumble state lasts until the clip, at its record's play speed, is past StumbleEnd of its length (Verified, FUN_140435570 ->
        // FUN_1405b3a40); no stat scales it.
        float seconds = StumbleEnd * lengths.Of(d.Clip) / (d.PlaySpeed > 0 ? d.PlaySpeed : 1);
        return seconds > 0 ? (chosen, seconds) : null;
    }

    /// <summary>
    /// The animation class's category (FUN_140520500, <b>Verified</b>): 4 in deep water for a race that swims, else 5 when held down or crawling,
    /// else 0.
    /// </summary>
    static int CategoryOf(CharacterCold cold) =>
        cold is { WaterState: 3, Race.Swims: true } ? AnimationLibrary.SwimmingCategory
        : cold.CarriedBy.IsNone && cold.Medical is { Prone: true } ? AnimationLibrary.GroundedCategory : 0;

    /// <summary>
    /// What a character holds and does, as the clips' conditions read it; leg health in per cent weighs the limp clips.
    /// </summary>
    static AnimationStance StanceOf(CharacterCold cold)
    {
        // The crawl records are prone; no standing clip (stumbles included) fits a crawler. Crouched is never together with prone (FUN_14051dda0).
        var stance = new AnimationStance
        {
            Right = HandHold.OfDrawn(cold.DrawnWeapon),
            Combat = cold.InCombat,
            Stealth = (cold.Orders & CharacterOrders.Sneak) != 0,
            CarryingLeft = !cold.Carrying.IsNone,
            BeingCarried = !cold.CarriedBy.IsNone,
            Prone = cold.CarriedBy.IsNone && cold.Medical is { Prone: true },
            Crouched = cold.Crouched && !(cold.CarriedBy.IsNone && cold.Medical is { Prone: true }),
        };
        stance = stance with { Category = CategoryOf(cold) };
        if (cold.Medical is not { } body) return stance;
        float left = 100, right = 100;
        foreach (var part in body.PartSpan)
        {
            if (part.Template.Type != Data.Gameplay.Bodies.BodyPartType.Leg) continue;
            if (part.Template.Side == Data.Gameplay.Bodies.BodySide.Left) left = MathF.Min(left, part.Fraction * 100);
            else right = MathF.Min(right, part.Fraction * 100);
        }
        return stance with { LeftLeg = left, RightLeg = right };
    }

    #endregion

    #region Layer slots

    /// <summary>
    /// A character lying in its ragdoll keeps the layers it had when it went down, unchanged (engine choice): the ragdoll starts from that pose on
    /// the tick it goes down, and the bones without a body (hands, feet, clavicles) keep it. One without layers yet (just loaded) takes the lying
    /// clip instead.
    /// </summary>
    static bool HoldsForRagdoll(CharacterAnimation a, bool down, bool carried, RagdollView ragdoll)
    {
        if (!down || carried || !ragdoll.Has || a.Count == 0) return false;
        a.WasDown = true;
        a.Action = -1;
        return true;
    }

    /// <summary>
    /// Starts a one-shot clip from its first frame (nothing when the data has no such clip).
    /// </summary>
    static void StartAction(CharacterAnimation a, int clip, bool stumble)
    {
        if (clip < 0) return;

        a.Action = clip;
        a.ActionTime = 0;
        a.ActionIsStumble = stumble;
        for (int k = 0; k < a.Count; k++)
            if (a.Layers[k].Definition == clip) a.Layers[k].Time = 0;
    }

    /// <summary>
    /// The index in <paramref name="a"/>'s layers of the layer playing <paramref name="definition"/>; -1 when none does.
    /// </summary>
    static int Find(CharacterAnimation a, int definition)
    {
        for (int k = 0; k < a.Count; k++) if (a.Layers[k].Definition == definition) return k;
        return -1;
    }

    /// <summary>
    /// Frees the faintest fading-out layer when all are in use; -1 when every layer is wanted.
    /// </summary>
    static int Evict(CharacterAnimation a)
    {
        int worst = -1;
        for (int k = 0; k < a.Count; k++)
            if (a.Layers[k].Target <= 0 && (worst < 0 || a.Layers[k].Weight < a.Layers[worst].Weight)) worst = k;
        return worst;
    }

    #endregion

    #region Server proxy

    /// <summary>
    /// Lightweight server-side animation step (<see cref="ServerScaling.AnimationProxy"/>): tracks action/stumble/get-up state, posture timers,
    /// <see cref="CharacterAnimation.HoldsStill"/>, root motion and compact <see cref="CharacterCold.AnimationIntent"/> without multi-layer blending.
    /// </summary>
    Vector2 ActProxy(CharacterAnimation a, CharacterCold cold, float speed, float dt, long tick, in CombatView fight, CharacterTask task,
        RagdollView ragdoll, bool approaching)
    {
        a.HeldIndex = -1;
        a.HeldRate = 1;
        a.HeldFlat = false;
        a.HeldTime = -1;
        if (Library.Animal(cold.RecordId) is { } animal)
            return ActProxyAnimal(a, cold, _animalPlans.Of(animal, cold.Race?.StringId ?? cold.Appearance?.Race.StringId), dt, tick, fight, ragdoll,
                task);

        return ActProxyHuman(a, cold, speed, dt, tick, fight, task, ragdoll, approaching);
    }

    /// <summary>
    /// Server animation proxy for an animal: tracks fall/action, technique root motion, door-bash/job clip and stores
    /// <see cref="CharacterCold.AnimationIntent"/>.
    /// </summary>
    Vector2 ActProxyAnimal(CharacterAnimation a, CharacterCold cold, AnimalPlan plan, float dt, long tick, in CombatView fight,
        RagdollView ragdoll, CharacterTask task)
    {
        float size = cold.Medical?.ScaleK ?? 1;
        if (!(size > 0.01f)) size = 1;
        bool laid = a.Rate == 0 && plan.Lying >= 0 && LiesInBed(cold);
        a.Rate = 1 / size;

        bool carried = !cold.CarriedBy.IsNone;
        bool down = cold.Medical?.Incapacitated ?? false;
        bool caged = cold.InSomething == Locks.HeldState.Imprisoned;
        bool sleeping = AnimalSleeps(cold, task);
        bool lies = down || sleeping;
        ushort flags = PackAnimalFlags(ragdoll, down, sleeping);

        if (caged && !_cagedAnimalFix)
        {
            (a.HoldsStill, a.ProxyTechClip) = (false, -1);
            StoreIntent(cold, -1, 0, 1, -1, -1, -1, 1, -1, -1, -1, 0, cold.WaterState, 0, flags);
            return Vector2.Zero;
        }

        if (!caged && down && !carried && ragdoll.Has)
        {
            (a.WasDown, a.Action, a.HoldsStill, a.ProxyTechClip) = (true, -1, false, -1);
            StoreIntent(cold, -1, 0, 1, -1, -1, -1, 1, -1, -1, -1, 0, cold.WaterState, 0, flags);
            return Vector2.Zero;
        }

        int prevAction = a.Action;
        float prevActionTime = a.ActionTime;
        if (lies && !a.WasDown && !carried && !ragdoll.Has && !caged && !laid) StartAction(a, plan.Fall, false);
        if (carried || !lies || caged) a.Action = -1;
        a.WasDown = lies;

        int technique = down || caged ? -1 : fight.Technique;
        if (a.Action >= 0)
        {
            var d = Library.Definitions[a.Action];
            a.ActionTime += dt * (d.PlaySpeed > 0 ? d.PlaySpeed : 1);
            if (a.ActionTime >= plan.Lengths.Of(d.Clip) && plan.Lying >= 0) a.Action = -1;
        }

        float actionBefore = a.Action == prevAction ? MathF.Max(prevActionTime, 0) : 0;
        var (heldClip, heldTime) = ResolveProxyAnimalHeld(cold, plan, task, tick, down);
        a.HoldsStill = DisablesMovement(a.Action) || DisablesMovement(technique) || DisablesMovement(heldClip);

        var root = ProxyRootMotion(a, technique, fight.Progress, actionBefore, plan.Lengths);
        float techProgress = technique >= 0 ? fight.Progress : 0;
        float techRate = technique >= 0 ? fight.PlayRate : 1;
        StoreIntent(cold, technique, techProgress, techRate, -1, -1, heldClip, 1, heldTime, -1, -1, 0, cold.WaterState, 0, flags);
        return root;
    }

    /// <summary>
    /// Server animation proxy for a humanoid character: updates fall/get-up, stumbles, held clips, posture timers, root motion and stores
    /// <see cref="CharacterCold.AnimationIntent"/>.
    /// </summary>
    Vector2 ActProxyHuman(CharacterAnimation a, CharacterCold cold, float speed, float dt, long tick, in CombatView fight, CharacterTask task,
        RagdollView ragdoll, bool approaching)
    {
        if (a.Rate == 0) a.Rate = cold.Appearance is { } look ? 2 - CharacterShape.MovementScaleOf(look) : 1;

        bool carried = !cold.CarriedBy.IsNone;
        var (down, crawling) = GroundPosture(cold, carried);
        bool inBed = cold.InSomething == Locks.HeldState.Bed, inCage = cold.InSomething == Locks.HeldState.Imprisoned;
        bool atTreatment = FirstAid.FirstAidSystem.AtTreatment(cold, task);
        bool swims = cold.Race?.Swims ?? false;
        byte legState = PackLegState(cold);

        if (!inCage && !inBed && down && !carried && ragdoll.Has)
        {
            (a.WasDown, a.Action, a.HoldsStill, a.ProxyTechClip, a.ProxyPostureClip) = (true, -1, false, -1, -1);
            ushort holdFlags = PackHumanFlags(cold, a, ragdoll, down, swims, approaching, atTreatment, heldFlat: false);
            StoreIntent(cold, -1, 0, 1, -1, -1, -1, 1, -1, -1, -1, (byte)cold.DrawnWeapon, cold.WaterState, legState, holdFlags);
            return Vector2.Zero;
        }

        UpdateFallAndGetUp(a, down, carried, crawling, inBed, inCage, ragdoll, atTreatment,
            cold.Medical is { StayingLow: true }, cold.Medical is { Crawling: true }, cold.GetUpWait != Combat.GetUpWait.None,
            CharacterFacts.GettingUp(cold, tick));
        int prevAction = a.Action;
        float prevActionTime = a.ActionTime;
        long prevSeenHit = a.SeenHit;
        int technique = TechniqueAndAction(a, cold, speed, dt, tick, down, carried, inBed, fight);
        float actionBefore = a.Action == prevAction && a.SeenHit == prevSeenHit ? MathF.Max(prevActionTime, 0) : 0;

        float liftTime = !down && !carried && cold.LiftTime >= 0 && task is CharacterTask.PickUp or CharacterTask.PutDown or CharacterTask.StealthKo
            ? cold.LiftTime : -1;
        int liftClip = liftTime >= 0 ? task == CharacterTask.StealthKo ? KnockoutClip : LiftClip : -1;
        var bodyLengths = LengthsOf(a, cold);
        var (heldClip, heldRate, heldFlat, heldTime) = liftClip >= 0
            ? (-1, 1f, false, -1f)
            : ResolveProxyHeld(a, cold, task, tick, speed, down, carried, crawling, inBed, inCage, swims, technique, bodyLengths);
        a.HoldsStill = DisablesMovement(a.Action) || DisablesMovement(technique) || DisablesMovement(heldClip) || DisablesMovement(liftClip);

        var root = ProxyRootMotion(a, technique, fight.Progress, actionBefore, bodyLengths);
        FinishPosturesProxy(a, cold, dt, bodyLengths);

        int painClip = ProxyPainClip(cold, down, carried, crawling, inBed, inCage, swims, approaching, speed, technique, a.Action, heldClip);
        int stumbleClip = fight.StumbleClip >= 0 ? fight.StumbleClip : -1;
        int stumbleStart = stumbleClip >= 0 ? fight.StumbleStart : -1;
        float techProgress = technique >= 0 ? fight.Progress : 0;
        float techRate = technique >= 0 ? fight.PlayRate : 1;
        ushort flags = PackHumanFlags(cold, a, ragdoll, down, swims, approaching, atTreatment, heldFlat);

        // A short knockout can fall entirely between snapshots. A get-up and a combat technique cannot play together.
        if (_getUp >= 0 && a.Action == _getUp && technique < 0)
        {
            flags |= (ushort)AnimationIntentFlags.GettingUp;
            techProgress = a.ActionTime;
        }

        StoreIntent(cold, technique, techProgress, techRate, stumbleClip, stumbleStart, heldClip, heldRate, heldTime, painClip, liftTime,
            (byte)cold.DrawnWeapon, cold.WaterState, PackLegState(cold), flags);
        return root;
    }

    /// <summary>
    /// Resolves the animal's door-bash swing or job clip for the server animation proxy.
    /// </summary>
    (int Clip, float Time) ResolveProxyAnimalHeld(CharacterCold cold, AnimalPlan plan, CharacterTask task, long tick, bool down)
    {
        if (down) return (-1, -1);
        if (AnimalSwing(cold, tick) is { Clip: >= 0 } swing) return (swing.Clip, SwingTime(cold, swing.Rate));
        if (JobClip(cold, plan, task) is >= 0 and var job) return (job, -1);

        return (-1, -1);
    }

    /// <summary>
    /// Resolves the active held, bed, cage, or crawl-use clip for the server animation proxy and updates <paramref name="a"/>'s held fields.
    /// </summary>
    (int Clip, float Rate, bool Flat, float Time) ResolveProxyHeld(CharacterAnimation a, CharacterCold cold, CharacterTask task, long tick,
        float speed, bool down, bool carried, bool crawling, bool inBed, bool inCage, bool swims, int technique, AnimationLengths lengths)
    {
        if (a.Action >= 0 || carried) return (-1, 1, false, -1);

        if (down)
        {
            if (inBed && HeldClip(CharacterTask.Sleep, cold, tick) is >= 0 and var lain && (Rigs is null || Plays(a, cold, lain)))
            {
                (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime) = (lain, BedRate, true, -1);
                if (cold.LeavingBed) (a.HeldRate, a.HeldFlat) = (-1, false);
                else
                {
                    ModTiming(a, cold, lain, tick, lengths);
                    ApplyFurnitureTiming(a, cold, CharacterTask.Sleep, lain, tick, lengths, outCold: true);
                }
                return (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime);
            }

            if (inCage && cold.CageClips.Ko is { } ko && SitClipOf(ko) is >= 0 and var foetal)
                return (foetal, 1, false, -1);

            return (-1, 1, false, -1);
        }

        if (technique >= 0) return (-1, 1, false, -1);

        if (inBed && HeldClip(CharacterTask.Sleep, cold, tick) is >= 0 and var bedClip && (Rigs is null || Plays(a, cold, bedClip)))
        {
            bool flat = task != CharacterTask.Sleep;
            (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime) = (bedClip, flat ? BedRate : HeldRateOf(task, cold, bedClip, tick), flat, -1);
            if (cold.LeavingBed) (a.HeldRate, a.HeldFlat) = (-1, false);
            else
            {
                ModTiming(a, cold, bedClip, tick, lengths);
                ApplyFurnitureTiming(a, cold, CharacterTask.Sleep, bedClip, tick, lengths, outCold: flat);
            }

            return (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime);
        }

        if (inCage)
        {
            if (Picking(cold, tick) && HeldClip(task, cold, tick) is >= 0 and var picking && (Rigs is null || Plays(a, cold, picking)))
            {
                (a.HeldIndex, a.HeldRate) = (picking, cold.PickWork.Rate);
                ModTiming(a, cold, picking, tick, lengths);
                return (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime);
            }

            if ((crawling ? cold.CageClips.Dazed : cold.CageClips.Idle) is { } cageClip && SitClipOf(cageClip) is >= 0 and var caged)
                return (caged, 1, false, -1);

            return (-1, 1, false, -1);
        }

        if (cold.WaterState == 3 && swims) return (-1, 1, false, -1);
        if (MathF.Abs(speed) >= MovingSpeed) return (-1, 1, false, -1);

        if (crawling && !inBed)
        {
            int crawlHeld = HeldClip(task, cold, tick);
            if (crawlHeld >= 0 && (crawlHeld == CrawlUseClip || crawlHeld == TreatingClip) && CrawlUseClip >= 0
                && (Rigs is null || Plays(a, cold, CrawlUseClip)))
            {
                if (crawlHeld == CrawlUseClip)
                {
                    (a.HeldIndex, a.HeldRate) = (CrawlUseClip, 1);
                    ModTiming(a, cold, CrawlUseClip, tick, lengths);
                    return (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime);
                }

                return (CrawlUseClip, 1, false, -1);
            }

            return (-1, 1, false, -1);
        }

        if (HeldClip(task, cold, tick) is not (>= 0 and var held) || (Rigs is not null && !Plays(a, cold, held)))
            return (-1, 1, false, -1);

        a.HeldIndex = held;
        a.HeldRate = HeldRateOf(task, cold, held, tick);
        a.HeldFlat = false;
        a.HeldTime = held == DismantlingClip && Swinging(cold, tick) ? SwingTime(cold, Library.Definitions[held].PlaySpeed) : -1;
        if (!cold.LeavingBed) ModTiming(a, cold, held, tick, lengths);
        ApplyFurnitureTiming(a, cold, task, held, tick, lengths);

        return (a.HeldIndex, a.HeldRate, a.HeldFlat, a.HeldTime);
    }

    /// <summary>
    /// Shared clip timing for registered multi-user furniture (<see cref="CharacterCold.OperateClipStart"/>): sets <see cref="CharacterAnimation.HeldTime"/>
    /// from the piece's shared start tick so coworkers, sitters and bed-sharers stay in step, at the clip's own <c>play speed</c> (not scaled by
    /// skill, which would pull a crew apart), or at the flat <see cref="BedRate"/> for one <paramref name="outCold"/> in a bed. Does not override a higher-priority held clip (<see cref="CharacterCold.ModClip"/>, crouching,
    /// bashing, lockpicking).
    /// </summary>
    void ApplyFurnitureTiming(CharacterAnimation a, CharacterCold cold, CharacterTask task, int held, long tick, AnimationLengths lengths,
        bool outCold = false)
    {
        if (cold.OperateClipStart is not { } start) return;
        if (ModHeld(cold, tick) >= 0) return;
        if (cold.StandingUp && SquatClip >= 0 || CrouchGoal(cold) != 0 && SquatClip >= 0 || Swinging(cold, tick) && DismantlingClip >= 0
            || Picking(cold, tick))
            return;

        bool hasLength = lengths.Of(Library.Definitions[held].Clip) > 0;
        if ((task == CharacterTask.Operate && cold.Operating)
            || (task == CharacterTask.Rest && cold.Ai?.SitClip is not null)
            || (task == CharacterTask.Sleep && cold.InSomething == Locks.HeldState.Bed && !cold.LeavingBed))
        {
            (a.HeldRate, a.HeldFlat) = outCold ? (BedRate, true) : (1, false);
            a.HeldTime = hasLength ? TimeFrom(held, start, tick, a.HeldRate, a.HeldFlat, lengths) : -1;
        }
    }

    /// <summary>
    /// Computes the root-motion delta for the active relocating action or technique on the server animation proxy.
    /// </summary>
    Vector2 ProxyRootMotion(CharacterAnimation a, int technique, float progress, float actionBefore, AnimationLengths lengths)
    {
        var root = Vector2.Zero;
        if (a.Action >= 0)
        {
            var d = Library.Definitions[a.Action];
            float now = Math.Clamp(MathF.Max(a.ActionTime, 0), 0, lengths.Of(d.Clip) * 0.999f);
            if (d.Relocates && now > actionBefore) root += lengths.Root(d.Clip, now) - lengths.Root(d.Clip, actionBefore);
        }

        if (technique < 0)
        {
            a.ProxyTechClip = -1;
            return root;
        }

        var td = Library.Definitions[technique];
        float length = lengths.Of(td.Clip);
        float techNow = Math.Clamp(progress * length, 0, length * 0.999f);
        float techBefore = a.ProxyTechClip == technique && techNow >= a.ProxyTechTime ? a.ProxyTechTime : 0;
        a.ProxyTechClip = technique;
        a.ProxyTechTime = techNow;
        if (td.Relocates && techNow > techBefore) root += lengths.Root(td.Clip, techNow) - lengths.Root(td.Clip, techBefore);

        return root;
    }

    /// <summary>
    /// Ends standing-up, crouch, and bed-exit postures on the server animation proxy using lightweight single-clip timer tracking.
    /// </summary>
    void FinishPosturesProxy(CharacterAnimation a, CharacterCold cold, float dt, AnimationLengths lengths)
    {
        bool active = false;
        if (cold.StandingUp)
        {
            if (a.HeldIndex < 0 || SquatClip < 0)
            {
                cold.StandingUp = false;
                if (cold.Medical is { } medical) medical.StayingLow = false;
            }
            else
            {
                active = true;
                float length = AdvanceProxyPosture(a, SquatClip, -1, dt, lengths);
                if (length > 0 && a.ProxyPostureTime < UnCrouchDone * length)
                {
                    cold.StandingUp = false;
                    if (cold.Medical is { } medical) medical.StayingLow = false;
                }
            }
        }
        else if (CrouchGoal(cold) is not 0 and var dir)
        {
            if (a.HeldIndex == SquatClip && SquatClip >= 0)
            {
                active = true;
                float length = AdvanceProxyPosture(a, SquatClip, dir, dt, lengths);
                if (length > 0)
                {
                    if (dir > 0 && a.ProxyPostureTime > CrouchSet * length) cold.Crouched = true;
                    else if (dir < 0 && a.ProxyPostureTime < UnCrouchDone * length) cold.Crouched = false;
                }
            }
        }
        else if (cold.Crouched && cold.Ai is not null)
        {
            cold.Crouched = false;
        }

        if (cold.LeavingBed && !cold.BedExitDone)
        {
            if (a.HeldIndex < 0 || a.HeldRate >= 0)
            {
                cold.BedExitDone = true;
            }
            else
            {
                active = true;
                float length = AdvanceProxyPosture(a, a.HeldIndex, -1, dt, lengths);
                if (length > 0 && a.ProxyPostureTime < UnCrouchDone * length) cold.BedExitDone = true;
            }
        }

        if (!active) a.ProxyPostureClip = -1;
    }

    /// <summary>
    /// Advances <see cref="CharacterAnimation.ProxyPostureTime"/> for <paramref name="clip"/> in <paramref name="direction"/> (+1 or -1) and
    /// returns the clip length.
    /// </summary>
    float AdvanceProxyPosture(CharacterAnimation a, int clip, int direction, float dt, AnimationLengths lengths)
    {
        var d = Library.Definitions[clip];
        float length = lengths.Of(d.Clip);
        if (a.ProxyPostureClip != clip)
        {
            a.ProxyPostureClip = clip;
            a.ProxyPostureTime = direction < 0 ? length * 0.999f : 0;
        }

        float speed = d.PlaySpeed > 0 ? d.PlaySpeed : 1;
        a.ProxyPostureTime = Math.Clamp(a.ProxyPostureTime + dt * speed * direction, 0, length * 0.999f);
        return length;
    }

    /// <summary>
    /// Computes the injury-hold pain clip index on the server animation proxy (-1 when none applies).
    /// </summary>
    int ProxyPainClip(CharacterCold cold, bool down, bool carried, bool crawling, bool inBed, bool inCage, bool swims, bool approaching, float speed,
        int technique, int action, int heldClip)
    {
        if (carried || down && !inBed && !inCage || cold.Medical is not { } medical) return -1;
        if (!cold.Carrying.IsNone || speed > PainHoldMaxSpeed || inCage && _prisonPoseFix) return -1;

        bool combat = cold.InCombat && !approaching;
        if (!combat && (crawling || swims)) return -1;

        var right = HandHold.OfDrawn(cold.DrawnWeapon);
        bool leftBusy = false, rightBusy = right.Holds;
        CheckBusyArms(technique, ref leftBusy, ref rightBusy);
        CheckBusyArms(action, ref leftBusy, ref rightBusy);
        CheckBusyArms(heldClip, ref leftBusy, ref rightBusy);
        bool leftFree = !leftBusy && medical.ArmWorks(left: true), rightFree = !rightBusy && medical.ArmWorks(left: false);

        return PainRecord(medical, leftFree, rightFree);
    }

    /// <summary>
    /// Marks <paramref name="leftBusy"/> / <paramref name="rightBusy"/> if clip <paramref name="index"/> uses that arm on the upper/whole body.
    /// </summary>
    void CheckBusyArms(int index, ref bool leftBusy, ref bool rightBusy)
    {
        if (index < 0) return;

        var d = Library.Definitions[index];
        if (d.Area is not (AnimationArea.Upper or AnimationArea.All)) return;

        leftBusy |= d.UsesLeftArm || d.Technique;
        rightBusy |= d.UsesRightArm || d.Technique;
    }

    /// <summary>
    /// Whether clip <paramref name="index"/> has <c>disables movement</c>.
    /// </summary>
    bool DisablesMovement(int index) => index >= 0 && Library.Definitions[index].DisablesMovement;

    /// <summary>
    /// Packs leg injury and prone/crawling state into a single byte for <see cref="AnimationIntent.LegState"/>.
    /// </summary>
    static byte PackLegState(CharacterCold cold)
    {
        if (cold.Medical is not { } body) return 0;

        byte state = 0;
        if (body.Prone && cold.ModHold is not { Seated: true }) state |= AnimationIntent.LegProne;
        if (body.Crawling) state |= AnimationIntent.LegCrawling;
        if (body.StayingLow) state |= AnimationIntent.LegStayingLow;

        float left = 100, right = 100;
        foreach (var part in body.PartSpan)
        {
            if (part.Template.Type != BodyPartType.Leg) continue;
            if (part.Template.Side == BodySide.Left) left = MathF.Min(left, part.Fraction * 100);
            else right = MathF.Min(right, part.Fraction * 100);
        }

        if (left <= 0) state |= AnimationIntent.LegLeftCrippled;
        else if (left <= 50) state |= AnimationIntent.LegLeftLimping;
        if (right <= 0) state |= AnimationIntent.LegRightCrippled;
        else if (right <= 50) state |= AnimationIntent.LegRightLimping;
        return state;
    }

    /// <summary>
    /// Packs humanoid boolean flags into <see cref="AnimationIntent.Flags"/>.
    /// </summary>
    static ushort PackHumanFlags(CharacterCold cold, CharacterAnimation a, RagdollView ragdoll, bool down, bool swims, bool approaching,
        bool atTreatment, bool heldFlat)
    {
        AnimationIntentFlags flags = AnimationIntentFlags.None;
        if (heldFlat) flags |= AnimationIntentFlags.HeldFlat;
        if (approaching) flags |= AnimationIntentFlags.Approaching;
        if (cold.LeavingBed) flags |= AnimationIntentFlags.LeavingBed;
        if (cold.Crouched) flags |= AnimationIntentFlags.Crouched;
        if (cold.StandingUp) flags |= AnimationIntentFlags.StandingUp;
        if (a.Strafing) flags |= AnimationIntentFlags.Strafing;
        if (atTreatment) flags |= AnimationIntentFlags.AtTreatment;
        if (ragdoll.Has) flags |= AnimationIntentFlags.HasRagdoll;
        if (ragdoll.WasWhole) flags |= AnimationIntentFlags.WasWholeRagdoll;
        if (down) flags |= AnimationIntentFlags.Down;
        if (swims) flags |= AnimationIntentFlags.Swims;
        if ((cold.DrawnWeapon & WeaponKinds.MeleeMark) != 0) flags |= AnimationIntentFlags.DrawnMeleeMark;
        return (ushort)flags;
    }

    /// <summary>
    /// Packs animal boolean flags into <see cref="AnimationIntent.Flags"/>.
    /// </summary>
    static ushort PackAnimalFlags(RagdollView ragdoll, bool down, bool sleeping)
    {
        AnimationIntentFlags flags = AnimationIntentFlags.Animal;
        if (ragdoll.Has) flags |= AnimationIntentFlags.HasRagdoll;
        if (ragdoll.WasWhole) flags |= AnimationIntentFlags.WasWholeRagdoll;
        if (down) flags |= AnimationIntentFlags.Down;
        if (sleeping) flags |= AnimationIntentFlags.AnimalSleeping;
        return (ushort)flags;
    }

    /// <summary>
    /// Stores the compact <see cref="AnimationIntent"/> on <paramref name="cold"/>, reusing the existing instance when all fields match.
    /// </summary>
    static void StoreIntent(CharacterCold cold, int technique, float techniqueProgress, float techniqueRate, int stumbleClip, int stumbleStart,
        int heldClip, float heldRate, float heldTime, int painClip, float liftTime, byte drawnWeapon, byte waterState, byte legState, ushort flags)
    {
        if (cold.AnimationIntent is { } prev
            && prev.Matches(technique, techniqueProgress, techniqueRate, stumbleClip, stumbleStart, heldClip, heldRate, heldTime, painClip, liftTime,
                drawnWeapon, waterState, legState, flags))
            return;

        cold.AnimationIntent = new AnimationIntent
        {
            Technique = technique,
            TechniqueProgress = techniqueProgress,
            TechniqueRate = techniqueRate,
            StumbleClip = stumbleClip,
            StumbleStart = stumbleStart,
            HeldClip = heldClip,
            HeldRate = heldRate,
            HeldTime = heldTime,
            PainClip = painClip,
            LiftTime = liftTime,
            DrawnWeapon = drawnWeapon,
            WaterState = waterState,
            LegState = legState,
            Flags = flags,
        };
    }

    #endregion

    #region Remote step

    /// <summary>
    /// Advances a replica's shadow <see cref="CharacterAnimation"/> one tick from <paramref name="snapshot"/> and <paramref name="intent"/>, reusing
    /// this system's exact blending, gait, idle, swim, crawl, pain and animal logic (<see cref="Replication.ReplicaAnimations"/>).
    /// </summary>
    internal void StepRemote(CharacterAnimation a, CharacterCold cold, CharacterSnapshot snapshot, AnimationIntent intent,
        float speed, float dt, ulong seed, ulong key, long tick, bool prisonPoseFix, bool cagedAnimalFix)
    {
        _prisonPoseFix = prisonPoseFix;
        _cagedAnimalFix = cagedAnimalFix;

        cold.RecordId = snapshot.RecordId;
        cold.Appearance = snapshot.Appearance;
        cold.CarriedBy = snapshot.CarriedBy;
        cold.Carrying = snapshot.Carrying;
        cold.Orders = snapshot.Orders;
        cold.InCombat = snapshot.InCombat;
        cold.LiftTime = intent.LiftTime;
        cold.WaterState = intent.WaterState;

        var lower = s_lowerScratch ??= [];
        var upper = s_upperScratch ??= [];
        a.HeldIndex = -1;
        a.HeldRate = 1;
        a.HeldFlat = false;
        a.HeldTime = -1;
        lower.Clear();
        upper.Clear();

        var fight = new CombatView(intent.Technique, intent.TechniqueProgress, -1, false, false, null, intent.StumbleClip, intent.StumbleStart)
        {
            PlayRate = intent.TechniqueRate,
        };
        var ragdoll = new RagdollView(intent.Has(AnimationIntentFlags.HasRagdoll), intent.Has(AnimationIntentFlags.WasWholeRagdoll));

        if (Library.Animal(cold.RecordId) is { } animal)
        {
            UpdateAnimal(a, cold, _animalPlans.Of(animal, cold.Race?.StringId ?? cold.Appearance?.Race.StringId), speed, dt, seed, key, tick, lower,
                fight, ragdoll, snapshot.Task, intent, snapshot.Scale, snapshot.Imprisoned, snapshot.InBed);
            return;
        }

        if (a.Rate == 0) a.Rate = cold.Appearance is { } look ? 2 - CharacterShape.MovementScaleOf(look) : 1;

        bool carried = !snapshot.CarriedBy.IsNone;
        bool down = intent.Has(AnimationIntentFlags.Down);
        bool prone = (intent.LegState & AnimationIntent.LegProne) != 0;
        bool crawling = !carried && prone;
        bool inBed = snapshot.InBed, inCage = snapshot.Imprisoned;
        if (!inCage && !inBed && HoldsForRagdoll(a, down, carried, ragdoll)) return;

        UpdateFallAndGetUp(a, down, carried, crawling, inBed, inCage, ragdoll, intent.Has(AnimationIntentFlags.AtTreatment),
            (intent.LegState & AnimationIntent.LegStayingLow) != 0, (intent.LegState & AnimationIntent.LegCrawling) != 0, a.WaitsToRise,
            gettingUp: false);
        a.WaitsToRise = (intent.LegState & AnimationIntent.LegStayingLow) != 0;
        int technique = TechniqueAndAction(a, cold, speed, dt, tick, down, carried, inBed, fight);
        SyncRemoteGetUp(a, intent);
        bool fullTechnique = technique >= 0 && Library.Definitions[technique].Area == AnimationArea.All;

        var stance = StanceOfRemote(snapshot, intent, carried, prone);
        var pose = new ClipPose(down, carried, crawling, inBed, inCage, technique, fullTechnique, snapshot.Task);
        int legs = 0;
        float legsShare = 1;
        PickClips(a, cold, stance, pose, speed, dt, seed, key, tick, lower, upper, ref legs, ref legsShare, intent);

        if (technique >= 0)
        {
            if (fullTechnique) lower.Clear();

            lower.Add((technique, 1));
        }

        if (!carried && (!down || inBed || inCage)) AddArmOverlay(a, cold, stance, crawling, inCage, speed, lower, intent);

        var (lift, liftTime) = PickLift(a, cold, snapshot.Task, down, carried, lower, ref legs);
        if (Rigs is not null) DropUnplayable(a, cold, lower, ref legs);

        Settle(a, lower, legs, lift, liftTime, technique, fight, speed, dt, LengthsOf(a, cold), 1, seed, key, tick, legsShare);
    }

    /// <summary>
    /// Follow the server's get-up clock even when no down pose arrived. End only a server-timed action when the flag clears,
    /// so a server without this flag still gets the local transition.
    /// </summary>
    void SyncRemoteGetUp(CharacterAnimation a, AnimationIntent intent)
    {
        if (_getUp < 0) return;

        if (intent.Has(AnimationIntentFlags.GettingUp))
        {
            if (a.Action != _getUp) StartAction(a, _getUp, false);

            a.ActionTime = intent.TechniqueProgress;
            a.RemoteGetUp = true;
            return;
        }

        if (a.RemoteGetUp && a.Action == _getUp) a.Action = -1;

        a.RemoteGetUp = false;
    }

    /// <summary>
    /// Builds an <see cref="AnimationStance"/> from a replica's <paramref name="snapshot"/> and <paramref name="intent"/>.
    /// </summary>
    static AnimationStance StanceOfRemote(CharacterSnapshot snapshot, AnimationIntent intent, bool carried, bool prone)
    {
        bool crawling = !carried && prone;
        int category = intent.WaterState == 3 && intent.Has(AnimationIntentFlags.Swims) ? AnimationLibrary.SwimmingCategory
            : crawling ? AnimationLibrary.GroundedCategory : 0;
        return new AnimationStance
        {
            Right = HandHold.OfDrawn(intent.DrawnWeaponKind()),
            Combat = snapshot.InCombat && !intent.Has(AnimationIntentFlags.Approaching),
            Stealth = (snapshot.Orders & CharacterOrders.Sneak) != 0,
            CarryingLeft = !snapshot.Carrying.IsNone,
            BeingCarried = carried,
            Prone = crawling,
            Crouched = intent.Has(AnimationIntentFlags.Crouched) && !crawling,
            Category = category,
            LeftLeg = intent.LeftLegHealth(),
            RightLeg = intent.RightLegHealth(),
        };
    }

    #endregion

    #region Publishing

    /// <summary>
    /// The layers to publish for a snapshot, written into <paramref name="into"/> (the snapshot's own list, cleared first): the record name (the
    /// renderer finds its track masks by it), the clip time in seconds and the weight. The weights are normalised as Kenshi's layers are
    /// (docs/animation.md "Layer managers"): the upper body (upper and whole-body clips) to a total of 1, the lower body to 1 minus the whole-body
    /// clips' weight (actions and <c>all</c> clips; a block is played without its lower-body tracks and keeps the legs' clips); overlays are left
    /// alone. Within a body half the layers fading out keep their weights and the wanted ones fill what is left (scaled up as well as down), so a
    /// cross-fade never lets the binding pose through; with only fading layers the total falls with them.
    /// </summary>
    public IReadOnlyList<AnimationLayer> Publish(CharacterAnimation a, List<AnimationLayer> into)
    {
        int visible = 0;
        float upperWanted = 0, upperFading = 0, fullWanted = 0, fullFading = 0, lowerWanted = 0, lowerFading = 0;
        for (int k = 0; k < a.Count; k++)
        {
            var layer = a.Layers[k];
            if (layer.Weight <= 0) continue;
            visible++;
            var d = Library.Definitions[layer.Definition];
            bool wanted = layer.Target > 0;
            switch (d.Area)
            {
                case AnimationArea.Lower:
                    if (wanted) lowerWanted += layer.Weight;
                    else lowerFading += layer.Weight;
                    break;
                case AnimationArea.Overlay:
                    break;
                default:
                    if (wanted) upperWanted += layer.Weight;
                    else upperFading += layer.Weight;

                    // a block keeps the legs' clips
                    if (d.Area == AnimationArea.All || d.IsAction && !d.Technique)
                    {
                        if (wanted) fullWanted += layer.Weight;
                        else fullFading += layer.Weight;
                    }

                    break;
            }
        }
        into.Clear();
        if (visible == 0) return into;
        var (upperWantedScale, upperFadingScale) = Fill(upperWanted, upperFading, 1);
        float lowerRoom = MathF.Max(0, 1 - fullWanted * upperWantedScale - fullFading * upperFadingScale);
        var (lowerWantedScale, lowerFadingScale) = Fill(lowerWanted, lowerFading, lowerRoom);
        into.EnsureCapacity(visible);
        for (int k = 0; k < a.Count; k++)
        {
            var layer = a.Layers[k];
            if (layer.Weight <= 0) continue;
            var d = Library.Definitions[layer.Definition];
            bool wanted = layer.Target > 0;
            float scale = d.Area switch
            {
                AnimationArea.Lower => wanted ? lowerWantedScale : lowerFadingScale,
                AnimationArea.Overlay => 1,
                _ => wanted ? upperWantedScale : upperFadingScale,
            };
            bool loops = d.Loop || d.Synchs || d.IsStrafe;
            into.Add(new AnimationLayer(d.Name, layer.Time, layer.Weight * scale)
            {
                Length = layer.Length,
                Definition = layer.Definition,
                Loops = loops,
                RecordId = d.Category != AnimationLibrary.AnimalCategory ? d.Id : null,
            });
        }
        return into;
    }

    /// <summary>
    /// The scales of a body half's wanted and fading layers for a total of <paramref name="total"/> (<c>FUN_1405b5c30</c>): while fading layers remain,
    /// wanted layers keep their stepped weights (clamped to <paramref name="total"/>) and fading layers fill what is left; without fading layers,
    /// wanted layers fill <paramref name="total"/>.
    /// </summary>
    static (float Wanted, float Fading) Fill(float wanted, float fading, float total)
    {
        if (wanted > 0)
        {
            float wantedScale = wanted > total || fading <= 0 ? total / wanted : 1;
            float fadingScale = fading > 0 ? MathF.Max(0, total - wanted * wantedScale) / fading : 1;
            return (wantedScale, fadingScale);
        }

        return (1, fading > total && fading > 0 ? total / fading : 1);
    }

    #endregion
}

/// <summary>
/// What the world asks to turn a character's animation state into the layers a snapshot carries.
/// </summary>
public interface IAnimationSource
{
    /// <summary>
    /// Writes the layers into <paramref name="into"/> (cleared first) and returns it.
    /// </summary>
    IReadOnlyList<AnimationLayer> Publish(CharacterAnimation animation, List<AnimationLayer> into);
}

/// <summary>
/// The combat state the animation follows: the technique playing (library index, -1 none) and its progress (0 to 1), and the last hit taken (tick, -1
/// none; heavy, from behind, the body part's LOCATIONAL_DAMAGE string id), and the hit reaction clip the combat system started (library index, -1
/// none) and its tick.
/// </summary>
public readonly record struct CombatView(
    int Technique,
    float Progress,
    int HitTick,
    bool HitHeavy,
    bool HitBehind,
    string? HitPart,
    int StumbleClip = -1,
    int StumbleStart = -1)
{
    /// <summary>
    /// No technique, no hit, no hit reaction.
    /// </summary>
    public static readonly CombatView None = new(-1, 0, -1, false, false, null);

    /// <summary>
    /// The technique's playback speed in clip seconds per second (the layer's +0x40 in <c>FUN_1405b5c30</c>), used to scale its fade-in rate; 1 when
    /// unset.
    /// </summary>
    public float PlayRate { get; init; } = 1;
}

/// <summary>
/// What the animation of one character needs to know of its ragdoll: whether it has one (it falls by it, not by the fall clip) and whether the whole
/// body was one.
/// </summary>
public readonly record struct RagdollView(bool Has, bool WasWhole);