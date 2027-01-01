using System.Collections.Concurrent;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using BepuUtilities.Collections;
using Meitou.Data.Characters;
using Meitou.Data.Physics;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// The parts of a body that are a ragdoll (the game's <c>RagdollPart</c>, <b>Verified</b> in <c>fcs_enums.def</c>; LOCATIONAL_DAMAGE <c>collapse
/// part</c> uses it).
/// </summary>
[Flags]
public enum RagdollPart
{
    /// <summary>
    /// No part.
    /// </summary>
    None = 0,
    /// <summary>
    /// The whole body.
    /// </summary>
    Whole = 1,
    /// <summary>
    /// The right arm.
    /// </summary>
    RightArm = 2,
    /// <summary>
    /// The left arm.
    /// </summary>
    LeftArm = 4,
    /// <summary>
    /// The head.
    /// </summary>
    Head = 8,
    /// <summary>
    /// The right leg.
    /// </summary>
    RightLeg = 16,
    /// <summary>
    /// The left leg.
    /// </summary>
    LeftLeg = 32,
    /// <summary>
    /// Carried.
    /// </summary>
    CarryMode = 2048,
    /// <summary>
    /// Any limb (arms, head and legs).
    /// </summary>
    Limbs = RightArm | LeftArm | Head | RightLeg | LeftLeg,
}

/// <summary>
/// Meitou: the hit that put a character down, as its new ragdoll starts: the speed (world units/s) of its own motion then plus a push along the blow,
/// that push alone, and the struck part's bone (null: none), whose body takes more of the push (<see cref="RagdollSystem"/>, docs/game/ragdolls.md
/// "Advanced ragdolls").
/// </summary>
public readonly record struct RagdollBlow(Vector3 Velocity, Vector3 Push, string? Bone)
{
    /// <summary>
    /// The moving box that struck it (a carrier's body, <see cref="CharacterCold.Strike"/>): each body's start speed is then the box's on it
    /// (<see cref="RagdollStrike.Hit"/>); null: none.
    /// </summary>
    public RagdollStrike? Strike { get; init; }
}

/// <summary>
/// What the animation system asks about ragdolls (in its parallel phase: answers are the last tick's state or fixed data).
/// </summary>
public interface IRagdollState
{
    /// <summary>
    /// Whether the character's look has a ragdoll (its race names a ragdoll file that binds to its skeleton).
    /// </summary>
    bool HasRagdoll(CharacterCold cold);
    /// <summary>
    /// Whether the whole body was a ragdoll at the end of the last tick.
    /// </summary>
    bool WasWhole(CharacterId id);
}

/// <summary>
/// What the world asks to publish a character's ragdoll.
/// </summary>
public interface IRagdollSource
{
    /// <summary>
    /// The bones the ragdoll sets, in the model space of the character's drawn placement; null without a ragdoll.
    /// </summary>
    BonePose? Publish(CharacterId id);
}

/// <summary>
/// Physics ragdolls (docs/game/ragdolls.md; engine choices in docs/simulation.md "Ragdolls"): the whole body of a knocked-out or dead character, the
/// forearms and head of a carried one (all but the carry bone of an animal), and a human's collapsed limbs. Bodies are built from the race's ragdoll
/// file on the character's animated pose; bodies the part mask does not simulate are pinned to the animation (kinematic). While the whole body is a
/// ragdoll the character's position follows the root body. Runs serially in the slow-world step after carrying and animation, and steps one Bepu
/// scene on the calling thread, so the state hash does not depend on the thread count.
/// </summary>
public sealed class RagdollSystem : ITickSystem, IStateHashed, IRagdollState, IRagdollSource, IDisposable
{
    #region State

    /// <summary>
    /// Getting up blends from the ragdoll's pose to the animation over this many seconds (<b>Observed</b>, <c>FUN_1407d3130</c>).
    /// </summary>
    public const float GetUpBlend = 0.75f;
    /// <summary>
    /// The edge of a square of static ground and buildings the scene is made of, in world units, on a grid from the origin (engine choice).
    /// </summary>
    public const float TileSize = 32;
    /// <summary>
    /// Ground tiles are kept this far round a moving ragdoll's root (<see cref="RagdollPhysics.Cover"/>).
    /// </summary>
    const float TileReach = 12;
    /// <summary>
    /// Ground tile units made in one tick (<see cref="RagdollPhysics.Cover"/>: a ground mesh 1, a building mesh
    /// <see cref="Physics.StaticTiles.BuildingUnits"/>), the starting ragdolls' first; a ragdoll whose tiles the budget does not reach starts on a later
    /// tick, the character animating meanwhile (engine choice: a zone's downed characters arriving together asked for 80-100 tiles in one tick, 45-60
    /// ms, and a town's building meshes came to its pending tiles in one tick when the zone was gathered; docs/simulation.md "Ragdolls").
    /// </summary>
    const int TileBudget = 8;
    /// <summary>
    /// Whole bodies started falling in one tick (a knockdown, a put-down, a stored squad's downed member coming back); the rest start on a later
    /// tick. A settled frozen saved ragdoll is not counted: it is the save's state and costs no settling. Engine choice: a build is 0.7 ms (bodies,
    /// joints, the ground probe), and a zone's arrivals asked for 20 in a tick.
    /// </summary>
    const int StartBudget = 4;
    /// <summary>
    /// Awake bodies from which the physics steps on the world's thread count. Below it the step runs on the calling thread: it costs the same
    /// (**Observed**, headless flight probe, 15-300 awake bodies: 0.4-0.8 ms either way, Bepu's default dispatcher spent 0.3 ms on signals and waits).
    /// A dispatcher worker preempted by the render, streaming or GC threads stalled the step for a scheduler quantum or more (16-85 ms waits in the
    /// probe's trace), which a single thread cannot suffer from another thread.
    /// </summary>
    const int ThreadedBodies = 256;
    /// <summary>
    /// Freezing (docs/game/ragdolls.md "Sleep and limits", <c>FUN_1407d2440</c>): not before this age, then within <see cref="FreezeWindow"/> when
    /// this share of the bodies (rounded down) is asleep; past the window by the ground test (<see cref="Settles"/>).
    /// </summary>
    public const float FreezeEarliest = 2, FreezeShare = 0.6f;
    /// <summary>
    /// The freeze window (seconds, the original's timer <c>+0x20</c> against 5): within it the still share freezes, past it the ground test decides.
    /// </summary>
    const float FreezeWindow = 5;
    /// <summary>
    /// The ground test's ray: from this far above the root straight down (mask <c>0x7f9e04</c>, the terrain and the buildings), freezing when it
    /// meets something within <see cref="FreezeGroundReach"/> of its start.
    /// </summary>
    const float FreezeRayRise = 20, FreezeGroundReach = 100;
    /// <summary>
    /// The window time a ground test still pending sets (<c>0x40933333</c>), so it asks again 0.4 s later.
    /// </summary>
    const float FreezePending = 4.6f;
    /// <summary>
    /// Meitou (<see cref="Bodies.BodyOptions.AdvancedRagdolls"/>, <b>engine choice</b>): a whole body resting on nothing (<see cref="Rests"/>) does
    /// not freeze before this age (game seconds); its freeze window starts again each tick until it lands. The timers run on game time and the
    /// physics on real time, so at 5x the window ends 1.4 real seconds after the fall began, and a body thrown off a wall by the blow was frozen in
    /// the air by the ground ray (upstream #1574), one at the top of its arc by the still share. Past this age the original's rules alone decide, so
    /// a body caught on something <see cref="Rests"/> misses still freezes.
    /// </summary>
    internal const float MidAirLimit = 30;
    /// <summary>
    /// A body rests when its centre is at most its own reach (<see cref="Reach"/>) and this much more above the terrain or a building's collision
    /// under it (<see cref="Rests"/>).
    /// </summary>
    internal const float RestGap = 3;
    /// <summary>
    /// The reach <see cref="Rests"/> gives each body when the ragdoll definition is not known (a save's pose before its ragdoll is made).
    /// </summary>
    const float UnknownReach = 10;
    /// <summary>
    /// Meitou (<b>engine choice</b>): a collapsed limb of a character still up dangles only within this of the camera
    /// (<see cref="World.ViewPosition"/>; about where the human body's first reduced mesh level starts), and one already dangling until 10 % farther;
    /// beyond, the limb follows the animation and the physics need not step for it. The original dangles them at any distance (docs/game/ragdolls.md
    /// "Sleep and limits"). A dedicated server measures from the characters of the human factions (<see cref="LimbAnchors"/>).
    /// </summary>
    public const float LimbReach = 300;
    /// <summary>
    /// A body is still relative to its deck under these squared speeds (the game's PhysX sleep velocities: linear² 2.25, angular² 1.96).
    /// </summary>
    const float StillLinear = 2.25f, StillAngular = 1.96f;
    /// <summary>
    /// How far under the terrain a body's centre must get, in world units, to count as through it (engine choice; a resting limb's centre is at least
    /// its radius, 0.4 and up, above it).
    /// </summary>
    const float SinkDepth = 1, MaxLift = 8;

    /// <summary>
    /// The skeleton rigs and ragdoll files.
    /// </summary>
    readonly CharacterRigs _rigs;
    /// <summary>
    /// Ground and buildings (null: the world's walkable ground, made on first use).
    /// </summary>
    IRagdollEnvironment? _environment;
    /// <summary>
    /// The body options (null: a new ragdoll starts at rest).
    /// </summary>
    readonly Bodies.BodyOptions? _options;
    /// <summary>
    /// The physics scene.
    /// </summary>
    readonly RagdollPhysics _physics = new();
    /// <summary>
    /// The other simulations' boxes in the scene (a carrier's body, <see cref="MovingObstacles"/>); made at the first.
    /// </summary>
    MovingObstacles? _obstacles;
    /// <summary>
    /// A dedicated server's stand-ins for the whole-body ragdolls (<see cref="ServerScaling.RootProxy"/>); made on the first tick of a world that has them.
    /// </summary>
    RootProxies? _proxies;
    /// <summary>
    /// The ragdolls by character.
    /// </summary>
    readonly Dictionary<CharacterId, Ragdoll> _ragdolls = [];
    /// <summary>
    /// The ragdolls' characters in the order they were made (the hash's order).
    /// </summary>
    readonly List<CharacterId> _order = [];
    /// <summary>
    /// The ragdoll file and its path of each look (see <see cref="FileOf"/>).
    /// </summary>
    readonly ConcurrentDictionary<CharacterAppearance, Lazy<(PhysicsFile File, string Path)?>> _files = new(ReferenceEqualityComparer.Instance);
    /// <summary>
    /// The ragdoll files by path, read once each.
    /// </summary>
    readonly ConcurrentDictionary<string, Lazy<PhysicsFile?>> _physicsFiles = new();
    /// <summary>
    /// The definitions by file, rig and scale (in hundredths).
    /// </summary>
    readonly ConcurrentDictionary<(string Path, SkeletonRig Rig, int Scale), Lazy<RagdollDefinition?>> _definitions = new();
    /// <summary>
    /// The shapes and inertias of each definition's bodies.
    /// </summary>
    readonly Dictionary<RagdollDefinition, (TypedIndex Shape, BodyInertia Inertia)[]> _shapes = new(ReferenceEqualityComparer.Instance);
    /// <summary>
    /// The animation system, looked up on first use.
    /// </summary>
    IAnimationSource? _animations;
    /// <summary>
    /// The collision tag of the next ragdoll.
    /// </summary>
    int _nextTag = 1;
    /// <summary>
    /// Real seconds of physics owed since the last step (SlowWorld); not saved or hashed.
    /// </summary>
    float _physicsDue;
    /// <summary>
    /// The physics dispatcher. Its memory pools are made on the first step with enough awake bodies to use the world's workers.
    /// </summary>
    readonly RagdollDispatcher _threads = new();

    /// <summary>
    /// Whole bodies restored at rest in this setup pass, before any of their colliders have contacts.
    /// </summary>
    readonly List<Ragdoll> _restoredAtRest = [];
    /// <summary>
    /// Moving ragdolls and those still due a finite check, in creation order. The passes around the solver skip the settled crowd.
    /// </summary>
    readonly List<Ragdoll> _stepBodies = [];
    /// <summary>
    /// The characters whose ragdoll <see cref="DropUnfinite"/> dropped, each warned of once.
    /// </summary>
    readonly HashSet<CharacterId> _unfinite = [];

    /// <summary>
    /// A ragdoll system on <paramref name="rigs"/>; the physics are warmed up once per process.
    /// </summary>
    /// <param name="environment">Ground and buildings; null: the world's walkable ground (<see cref="WalkabilityEnvironment"/>).</param>
    /// <param name="options">The body options whose <see cref="Bodies.BodyOptions.AdvancedRagdolls"/> gives a new ragdoll its start speed; null: at
    /// rest, as the original.</param>
    public RagdollSystem(CharacterRigs rigs, IRagdollEnvironment? environment = null, Bodies.BodyOptions? options = null)
    {
        this._rigs = rigs;
        this._environment = environment;
        this._options = options;
        RagdollPhysics.WarmUpOnce();
    }

    /// <summary>
    /// Ragdolls in play (frozen ones included) and how many are moving.
    /// </summary>
    public int Count => _ragdolls.Count + (_proxies?.Count ?? 0);
    /// <summary>
    /// The articulated ragdolls moving (a server's root proxies are <see cref="MovingProxies"/>).
    /// </summary>
    public int Moving { get; private set; }
    /// <summary>
    /// The root proxies moving (<see cref="ServerScaling.RootProxy"/>).
    /// </summary>
    public int MovingProxies => _proxies?.Moving ?? 0;
    /// <summary>
    /// The moving ones by kind: carried, whole-body (falling or settling) and limbs only (a collapsed arm or leg of a character still up).
    /// </summary>
    public int MovingCarried { get; private set; }
    /// <summary>
    /// The whole-body ragdolls moving.
    /// </summary>
    public int MovingWhole { get; private set; }
    /// <summary>
    /// The limbs-only ragdolls moving.
    /// </summary>
    public int MovingLimbs { get; private set; }
    /// <summary>
    /// The physics scene's static tiles.
    /// </summary>
    public int Tiles => _physics.Tiles.Count;

    /// <summary>
    /// The boxes of other simulations the ragdolls meet (<see cref="MovingObstacles"/>).
    /// </summary>
    public MovingObstacles Obstacles => _obstacles ??= new MovingObstacles(_physics);

    /// <summary>
    /// Bodies the physics steps (its awake set, ground tiles included).
    /// </summary>
    public int AwakeBodies => _physics.Simulation.Bodies.ActiveSet.Count;

    /// <summary>
    /// One character's ragdoll: its definition, parts, bodies and joints, pose, and the bones it last published.
    /// </summary>
    sealed class Ragdoll
    {
        /// <summary>
        /// The character.
        /// </summary>
        public required CharacterId Id;
        /// <summary>
        /// The ragdoll's definition.
        /// </summary>
        public required RagdollDefinition Definition;
        /// <summary>
        /// The character's pose setup.
        /// </summary>
        public required CharacterPoseSetup Setup;
        /// <summary>
        /// The scale of the definition.
        /// </summary>
        public required float Scale;
        /// <summary>
        /// An animal's carry bone handle (RACE <c>carry bone</c>, else the skeleton's root; <c>FUN_1407d3850</c>), -1 without one. A bone, not an
        /// actor name: the dog ragdoll's root actor is named <c>Actor</c> and moves <c>Bip01</c>.
        /// </summary>
        public int CarryBone = -1;
        /// <summary>
        /// While carried: the placement it hangs in (<see cref="Placement"/>), where it falls from when set down or dropped.
        /// </summary>
        public Matrix4x4? HungIn;
        /// <summary>
        /// For a carried animal: the latest target poses for its pinned body, swept over the next physics step by <see cref="DriveCarriedPins"/>
        /// instead of teleporting with zero velocity.
        /// </summary>
        public RigidTransform[]? PinTarget;
        /// <summary>
        /// The parts that are a ragdoll.
        /// </summary>
        public RagdollPart Mask;
        /// <summary>
        /// The collision tag of its bodies.
        /// </summary>
        public int Tag;
        /// <summary>
        /// By body: its handle when it is in the scene.
        /// </summary>
        public BodyHandle?[] Bodies = [];
        /// <summary>
        /// By body: whether it is simulated (else pinned to the animation).
        /// </summary>
        public bool[] Dynamic = [];
        /// <summary>
        /// The joints in the scene.
        /// </summary>
        public readonly List<ConstraintHandle> Joints = [];
        /// <summary>
        /// The character's placement (position and turn, no size) when the ragdoll last came into the scene: the frame of its joints to the world,
        /// as the game builds them at the ragdoll's insert pose (<see cref="RagdollDefinition.WorldJoints"/>).
        /// </summary>
        public RigidTransform Insert = RigidTransform.Identity;
        /// <summary>
        /// The kinematic body with no shape at <see cref="Insert"/> that stands for the world in those joints, while one is in the scene.
        /// </summary>
        public BodyHandle? Anchor;
        /// <summary>
        /// Advanced ragdolls: the joints have soft limits (set when the bodies are built), and the relaxed pull of <see cref="Tone"/> (its servos in
        /// <see cref="Relax"/>).
        /// </summary>
        public bool Soft;
        /// <summary>
        /// The relaxed pull the joints get (see <see cref="Soft"/>).
        /// </summary>
        public Tone Tone;
        /// <summary>
        /// The servos of <see cref="Tone"/>.
        /// </summary>
        public readonly List<ConstraintHandle> Relax = [];
        /// <summary>
        /// By body: the last world pose (also kept for bodies not in the scene while getting up).
        /// </summary>
        public RigidTransform[] Pose = [];
        /// <summary>
        /// Whether it is frozen.
        /// </summary>
        public bool Frozen;

        /// <summary>
        /// Whether its bodies were found finite since they last changed while frozen (<see cref="IsKnownFinite"/>): what moves a frozen body
        /// clears it.
        /// </summary>
        public bool FoundFinite;

        /// <summary>
        /// Whether it was frozen only because its zone left <see cref="World.ActiveZones"/>, and should thaw once that zone loads.
        /// </summary>
        public bool Unloaded;

        /// <summary>
        /// What its bodies touched in the last step: a moving obstacle (its owner; 0: none) and the ground or a building
        /// (<see cref="BodyTag.TouchedObstacle"/>, <see cref="BodyTag.TouchedGround"/>).
        /// </summary>
        public int Support;
        /// <summary>
        /// Whether its bodies touched the ground or a building in the last step.
        /// </summary>
        public bool Grounded;
        /// <summary>
        /// The moving obstacle it is frozen onto (its owner; 0: none; <see cref="Ride"/>), whether it also lay on the ground then, and each
        /// body's pose in the obstacle's space.
        /// </summary>
        public int Carrier;
        /// <summary>
        /// Whether, frozen onto an obstacle, it also lay on the ground (it wakes once the obstacle moves).
        /// </summary>
        public bool Mixed;
        /// <summary>
        /// Each body's pose in its carrier's space while frozen onto it.
        /// </summary>
        public RigidTransform[] Local = [];
        /// <summary>
        /// The moving obstacle that struck its character, which it passes through until <see cref="PassUntil"/> (a tick; 0: none).
        /// </summary>
        public int PassObstacle;
        /// <summary>
        /// The tick until which it passes through <see cref="PassObstacle"/>.
        /// </summary>
        public long PassUntil;
        /// <summary>
        /// The seconds since the whole-body ragdoll started (see <see cref="FreezeEarliest"/>).
        /// </summary>
        public float Age;
        /// <summary>
        /// The <see cref="Age"/> its freeze window began at: <see cref="FreezeEarliest"/>, later the age of a ground test that found it in the air
        /// (the window starts again).
        /// </summary>
        public float WindowStart = FreezeEarliest;
        /// <summary>
        /// Seconds of the get-up blend left (0: none), and the bones it blends from, in world space.
        /// </summary>
        public float BlendLeft;
        /// <summary>
        /// The published bones and the placement they were made in: a frozen ragdoll still in it hands over the same object (the renderer poses it
        /// again only for new bones).
        /// </summary>
        public BonePose? Published;
        /// <summary>
        /// The placement <see cref="Published"/> was made in.
        /// </summary>
        public Matrix4x4 PublishedIn;
        /// <summary>
        /// A replica's: the ticks in a row the body has been cut off from the server's place (<see cref="CutOff"/>).
        /// </summary>
        public int CutOffTicks;
        /// <summary>
        /// A replica's: how often this body was put back at the server's place (<see cref="MaxPutBacks"/>).
        /// </summary>
        public int PutBacks;
        /// <summary>
        /// A replica's: how far above the server's place the root was started (<see cref="AtRoot"/>), less what it has come down since.
        /// </summary>
        public float Lift;
        /// <summary>
        /// Whether any body is in the scene.
        /// </summary>
        public bool InScene => Bodies.Any(b => b is not null);
    }

    #endregion

    #region What the animation system asks

    /// <summary>
    /// Whether a character's look has a ragdoll file and a rig.
    /// </summary>
    public bool HasRagdoll(CharacterCold cold) => cold.Appearance is { } look && FileOf(look) is not null && _rigs.For(look) is not null;

    /// <summary>
    /// Whether the character's ragdoll is a whole-body one.
    /// </summary>
    public bool WasWhole(CharacterId id) =>
        _ragdolls.TryGetValue(id, out var r) && (r.Mask & RagdollPart.Whole) != 0 || _proxies?.IsWhole(id) == true;

    /// <summary>
    /// Whether the character has a ragdoll in play, frozen, blending out of or a root proxy (a replica's shadow world drops a shadow once it has
    /// none).
    /// </summary>
    internal bool InPlay(CharacterId id) => _ragdolls.ContainsKey(id) || _proxies?.IsWhole(id) == true;

    /// <summary>
    /// Where the character's whole-body ragdoll has its root (the character's position while it is down); null without one.
    /// </summary>
    internal Vector3? RootOf(CharacterId id) =>
        _ragdolls.TryGetValue(id, out var r) && (r.Mask & RagdollPart.Whole) != 0 && r.Pose.Length > 0 ? r.Definition.RootAt(r.Pose) : null;

    /// <summary>
    /// Debug (the console's <c>ragdoll-dump</c>): the character's bodies in world space and each joint's twist angle against its limits, one line
    /// each; null without a ragdoll.
    /// </summary>
    public string? Describe(CharacterId id)
    {
        if (_proxies?.Describe(id) is { } proxy) return proxy;
        if (!_ragdolls.TryGetValue(id, out var r) || r.Pose.Length != r.Definition.Bodies.Length) return null;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"mask {r.Mask} tone {r.Tone} frozen {r.Frozen} carrier {r.Carrier} age {r.Age:0.00}"));
        var d = r.Definition;
        for (int b = 0; b < d.Bodies.Length; b++) sb.AppendLine(DescribeBody(r, b));

        foreach (var j in d.Joints) sb.AppendLine(DescribeJoint(r, j));

        return sb.ToString();
    }

    /// <summary>
    /// A <see cref="Describe"/> line of body <paramref name="b"/>: whether it is dynamic, its position and its local Y axis in world space.
    /// </summary>
    static string DescribeBody(Ragdoll r, int b)
    {
        var p = r.Pose[b];
        var up = Vector3.Transform(Vector3.UnitY, p.Rotation);
        string name = r.Definition.Bodies[b].Name;
        bool dynamic = b < r.Dynamic.Length && r.Dynamic[b];
        string position = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"pos=({p.Position.X:0.00},{p.Position.Y:0.00},{p.Position.Z:0.00})");

        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"body {name} dyn={dynamic} {position} localY=({up.X:0.00},{up.Y:0.00},{up.Z:0.00})");
    }

    /// <summary>
    /// A <see cref="Describe"/> line of joint <paramref name="j"/>: its twist and swing (degrees) against its limits.
    /// </summary>
    static string DescribeJoint(Ragdoll r, RagdollJoint j)
    {
        float deg = 180 / MathF.PI;
        var d = r.Definition;
        var qa = r.Pose[j.A].Rotation * j.BasisA;
        var qb = r.Pose[j.B].Rotation * j.BasisB;
        var rel = Quaternion.Conjugate(qa) * qb;
        if (rel.W < 0) rel = new Quaternion(-rel.X, -rel.Y, -rel.Z, -rel.W);

        float twist = 2 * StrictMathF.Atan2(rel.Z, rel.W) * deg;
        float swing = 2 * StrictMathF.Asin(Math.Clamp(MathF.Sqrt(rel.X * rel.X + rel.Y * rel.Y), 0, 1)) * deg;
        string bodies = $"{d.Bodies[j.A].Name} -> {d.Bodies[j.B].Name}";

        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"joint {bodies} {j.Type} twist={twist:0.0} swing={swing:0.0} limits=[{j.Low * deg:0},{j.High * deg:0}] swingMax={j.Swing * deg:0}");
    }

    /// <summary>
    /// The bones the character's ragdoll last published; null without one.
    /// </summary>
    public BonePose? Publish(CharacterId id) => _ragdolls.TryGetValue(id, out var r) ? r.Published : null;

    /// <summary>
    /// The ragdoll file of a look and its path; null when the race has none or it does not read. A static factory given the system: nothing allocated
    /// on a hit. The file itself is read once per path (one a race and sex), not once per look: every character has a look of its own, and reading it
    /// again for each one put a file read in the tick of every character streamed in (docs/simulation.md "Ragdolls").
    /// </summary>
    (PhysicsFile File, string Path)? FileOf(CharacterAppearance look) => _files.GetOrAdd(look, static (a, self) => new(() =>
    {
        // RACE male ragdoll / female ragdoll (the female file only for a female look; docs/game/ragdolls.md "RagdollPart and requests").
        var name = a.Race.GetPath(a.Female ? "female ragdoll" : "male ragdoll") is { Length: > 0 } f ? f : a.Race.GetPath("male ragdoll");
        if (string.IsNullOrEmpty(name) || self._rigs.Find(name) is not { } path) return null;
        return self._physicsFiles.GetOrAdd(path, static p => new(() =>
        {
            try
            {
                return PhysicsFile.ReadFile(p);
            }
            catch (Exception e) when (e is FormatException or IOException)
            {
                return null;
            }
        })).Value is { } file ? (file, path) : null;
    }), this).Value;

    /// <summary>
    /// The definition of a look's ragdoll file on <paramref name="rig"/> at <paramref name="scale"/> (cached); null without a file.
    /// </summary>
    RagdollDefinition? DefinitionOf(CharacterAppearance look, SkeletonRig rig, float scale)
    {
        if (FileOf(look) is not { } file) return null;
        int key = (int)MathF.Round(scale * 100);
        return _definitions.GetOrAdd((file.Path, rig, key), _ => new(() => RagdollDefinition.Build(file.File, rig, key / 100f, Hull))).Value;
    }

    /// <summary>
    /// The bone a carried animal's ragdoll is pinned by: RACE <c>carry bone</c> when the skeleton has it, else the skeleton's root
    /// (<c>FUN_1407d3850</c>); -1 for neither.
    /// </summary>
    static int CarryBoneOf(CharacterAppearance look, SkeletonRig rig)
    {
        if (look.Race.GetString("carry bone") is { Length: > 0 } named && rig.Handle(named) is int bone) return bone;
        var root = rig.Skeleton.Bones.FirstOrDefault(b => b.Parent is null)?.Name;
        return root is not null && rig.Handle(root) is int handle ? handle : -1;
    }

    /// <summary>
    /// The convex hull points of a cooked mesh; null when it is missing or does not read.
    /// </summary>
    Vector3[]? Hull(string cooked)
    {
        if (_rigs.Find(cooked) is not { } path) return null;
        try
        {
            return CookedMeshReader.ReadConvex(File.ReadAllBytes(path)).Vertices;
        }
        catch (Exception e) when (e is FormatException or IOException or InvalidDataException)
        {
            return null;
        }
    }

    #endregion

    #region The tick

    /// <summary>
    /// The least radius of the sphere that stands in for a body whose own shape has no finite inertia (<see cref="StandIn"/>).
    /// </summary>
    const float MinRadius = 0.05f;

    /// <summary>
    /// What step 1's parallel look found for one slot (<see cref="Prepare"/>): whether the slot is set up this tick, the parts it wants, where a
    /// carried body hangs, and the pose of the pinned bodies of a ragdoll that keeps its mask (null: none, or <see cref="SetUp"/> makes its own).
    /// </summary>
    readonly record struct Prepared(bool Ready, RagdollPart Wanted, CarryAttach? Attach, RigidTransform[]? Animated);

    /// <summary>
    /// The slots a job of step 1's parallel look takes.
    /// </summary>
    const int SlotsPerJob = 32;

    /// <summary>
    /// A server with root proxies and no articulated ragdolls looks at fewer slots than this inline (<see cref="SetUpProxiesOnly"/>); from it, the
    /// looks fan out over the world's threads (<see cref="PrepareAll"/>) and the commits stay serial in slot order. Engine choice: below it waking
    /// the pool costs more than the looks.
    /// </summary>
    const int InlineProxySlots = 512;

    /// <summary>
    /// Step 1's look by slot this tick (<see cref="Prepare"/>), taken and cleared by <see cref="SetUp"/>.
    /// </summary>
    Prepared[] _prepared = [];

    /// <summary>
    /// A dedicated server's stand-in for the camera of the limb cull (<see cref="BeyondLimbReach"/>).
    /// </summary>
    readonly LimbAnchors _limbAnchors = new();

    /// <summary>
    /// <c>Character::isRagdoll</c> (<c>FUN_1407d1440</c>): carried or whole-body ragdolled, the WHOLE or CARRY_MODE parts of <see cref="Wanted"/>;
    /// the simulation's rule, whether or not the host has the rig to show it (the original needs a visual or death to ragdoll).
    /// </summary>
    internal static bool IsRagdoll(CharacterCold cold) => (WantedBody(cold) & (RagdollPart.Whole | RagdollPart.CarryMode)) != 0;

    /// <summary>
    /// The parts that should be a ragdoll now (docs/game/ragdolls.md "Triggers").
    /// </summary>
    static RagdollPart Wanted(CharacterCold cold)
    {
        var body = WantedBody(cold);
        if (body != RagdollPart.None || cold.Remote is not null || cold.ModHold is { Seated: true }) return body;
        if (cold.InSomething != Locks.HeldState.None) return body;

        // A human's collapsed limbs, not a robotic one (animals have none).
        if (cold.Fighter is { IsAnimal: true } || cold.Medical is not { } medical || cold.Race is not { } race) return RagdollPart.None;
        var parts = RagdollPart.None;

        // A leg goes by the crawl's own test (the tick keeps its bits on while the character crawls), an arm by h - s + rig < 0.
        foreach (var p in medical.PartSpan)
        {
            if (p.Template.Collapses && (p.IsLeg ? p.LegDown(medical.LegKoPoint) : p.IsDown) && !p.IsRobotic(race))
                parts |= (RagdollPart)p.Template.CollapsePart & RagdollPart.Limbs;
        }

        return parts;
    }

    /// <summary>
    /// <see cref="Wanted"/> without the collapsed limbs of a character that stands: the whole body or the carried one, or what the server says of a
    /// replica's shadow. Reads no body part, so the senses can ask it of everyone they look at.
    /// </summary>
    static RagdollPart WantedBody(CharacterCold cold)
    {
        // A replica's shadow of a character: what the server says it wants.
        if (cold.Remote is { } remote) return remote.Parts;

        // In a bed or a cage: no ragdoll ("on" requests are refused in furniture, and using it releases all).
        if (cold.InSomething != Locks.HeldState.None || cold.ModHold is { Seated: true }) return RagdollPart.None;

        bool carried = !cold.CarriedBy.IsNone;
        if (cold.Medical is { Incapacitated: true }) return carried ? RagdollPart.CarryMode : RagdollPart.Whole;

        return carried ? RagdollPart.CarryMode : RagdollPart.None;
    }

    /// <summary>
    /// Tick for which <see cref="CollectSlowWorldChunk"/> already prepared <see cref="_prepared"/> (-1: none).
    /// </summary>
    long _ragCollectedTick = -1;

    /// <summary>
    /// Character lifecycle at collection. An earlier slow-world system can remove a character or reuse its slot without changing the high-water mark.
    /// </summary>
    long _ragCollectedLifecycle;

    /// <summary>
    /// Prepares ragdoll collection for the unified parallel slow-world pass: cleans up gone ragdolls and sizes <see cref="_prepared"/>.
    /// </summary>
    internal bool BeginSlowWorldCollect(World world, int highWater)
    {
        _animations ??= world.Systems.OfType<IAnimationSource>().FirstOrDefault();
        if (world.Settings.Server is { RootProxy: true }) _proxies ??= new RootProxies(ProxyStartOf);
        if (_proxies is not null && _ragdolls.Count == 0 && highWater < InlineProxySlots) return false;

        var table = world.Characters;
        foreach (var id in _order)
            if (!table.TryResolveNext(id, out _)) Destroy(_ragdolls[id]);
        _order.RemoveAll(id => !_ragdolls.ContainsKey(id));

        MakeRoom(highWater);
        _ragCollectedLifecycle = table.LifecycleVersion;
        _ragCollectedTick = world.Tick;
        return true;
    }

    /// <summary>
    /// Leaves room for arriving characters so a rising high water does not allocate another full array each tick.
    /// </summary>
    void MakeRoom(int count)
    {
        if (_prepared.Length < count) _prepared = new Prepared[Math.Max(count, _prepared.Length * 2)];
    }

    /// <summary>
    /// Runs ragdoll preparation for slots in <c>[from, to)</c> during the unified parallel slow-world collect pass.
    /// </summary>
    internal void CollectSlowWorldChunk(World world, int from, int to)
    {
        var table = world.Characters;
        bool hasRagdolls = _ragdolls.Count > 0;
        bool hasProxies = _proxies is { Count: > 0 };
        var nextTask = table.NextTaskColumn;
        var posture = table.ColumnOf(ColdColumn.Posture);
        var carried = table.ColumnOf(ColdColumn.Carried);
        var ragdollInput = table.ColumnOf(ColdColumn.RagdollInput);
        for (int i = from; i < to; i++)
        {
            if (nextTask[i] == HotColumns.DeadTask)
            {
                _prepared[i] = default;
                continue;
            }

            if ((posture[i] & (byte)(PostureBits.Incapacitated | PostureBits.LimbDown)) == 0
                && carried[i] == 0 && ragdollInput[i] == 0
                && (!hasRagdolls || !_ragdolls.ContainsKey(table.IdOf(i)))
                && (!hasProxies || !_proxies!.IsWhole(table.IdOf(i))))
            {
                _prepared[i] = default;
                continue;
            }

            _prepared[i] = Prepare(world, i);
        }
    }

    /// <summary>
    /// The tick's ragdolls: the gone ones destroyed, then the masks, builds and pins, the physics step, and the poses back and published.
    /// </summary>
    public void SlowWorld(World world)
    {
        _animations ??= world.Systems.OfType<IAnimationSource>().FirstOrDefault();
        var table = world.Characters;
        var env = _environment ??= new WalkabilityEnvironment(world.Walkability);
        if (world.Settings.Server is { RootProxy: true }) _proxies ??= new RootProxies(ProxyStartOf);
        float dt = world.TickSeconds, stepDt = RagdollPhysics.StepOf(dt, world.PhysicsSpeed);   // the timers run in game time, the physics in real time
        long tick = world.Tick;

        // Ragdolls of characters that are gone (also re-checked in case an earlier slow-world system removed one).
        foreach (var id in _order)
            if (!table.TryResolveNext(id, out _)) Destroy(_ragdolls[id]);
        _order.RemoveAll(id => !_ragdolls.ContainsKey(id));

        // 1. Masks, building and pinning: each slot's own look in parallel (reusing the unified collect pass when it already ran), then the builds,
        // budgets and physics bodies serially in slot order.
        int highWater = table.HighWater;
        bool preCollected = _ragCollectedTick == tick && _ragCollectedLifecycle == table.LifecycleVersion;
        _ragCollectedTick = -1;
        if (!preCollected && _proxies is not null && _ragdolls.Count == 0 && highWater < InlineProxySlots)
        {
            SetUpProxiesOnly(world, highWater, env, dt);
            world.Profile.Part("rag setup");
        }
        else
        {
            if (!preCollected) PrepareAll(world, highWater);
            world.Profile.Part("rag look");   // F12: the masks, the carried bodies' hangs and the pins' animated poses, in parallel

            int tilesLeft = TileBudget, startsLeft = StartBudget;
            for (int i = 0; i < highWater; i++) SetUp(world, i, env, dt, tick, ref tilesLeft, ref startsLeft);
            SleepRestored();

            world.Profile.Part("rag setup");   // F12: the builds, the pins and the ground tiles
        }

        // 2. The step.
        Step(world, dt, stepDt);
        world.Profile.Part("rag step");
        _proxies?.Step(world, env, dt, _obstacles);
        if (_proxies is not null) world.Profile.Part("rag proxy");

        // 3. Poses back, the whole body's position, freezing, publishing.
        PosesBack(world, env, dt);
        _order.RemoveAll(id => !_ragdolls.ContainsKey(id));
        world.Profile.Part("rag back");
        _physics.Tiles.Sweep(tick);
        world.Profile.Part("rag sweep");
    }

    /// <summary>
    /// Step 1 inline on a server using <see cref="RootProxies"/> with no articulated ragdolls and fewer than <see cref="InlineProxySlots"/> slots:
    /// each slot's look (<see cref="Prepare"/>, no pins without a ragdoll) then its commit, without waking the worker pool. The same result as
    /// <see cref="PrepareAll"/> and <see cref="SetUp"/>: a commit changes only its own slot's character and proxy, which no other slot's look reads.
    /// </summary>
    void SetUpProxiesOnly(World world, int count, IRagdollEnvironment env, float dt)
    {
        var table = world.Characters;
        var next = table.Next;
        var proxies = _proxies!;
        var nextTask = table.NextTaskColumn;
        var posture = table.ColumnOf(ColdColumn.Posture);
        var carried = table.ColumnOf(ColdColumn.Carried);
        var ragdollInput = table.ColumnOf(ColdColumn.RagdollInput);
        bool hasProxies = proxies.Count > 0;
        bool advanced = _options is { AdvancedRagdolls: true };
        for (int i = 0; i < count; i++)
        {
            if (nextTask[i] == HotColumns.DeadTask) continue;
            if ((posture[i] & (byte)(PostureBits.Incapacitated | PostureBits.LimbDown)) == 0
                && carried[i] == 0 && ragdollInput[i] == 0
                && (!hasProxies || !proxies.IsWhole(table.IdOf(i))))
            {
                continue;
            }

            var prepared = Prepare(world, i);
            if (!prepared.Ready || proxies.SetUp(world, i, prepared.Wanted, advanced)) continue;

            var cold = table.Cold(i)!;
            cold.CarryAttach = prepared.Attach;
            NoRagdoll(ref next[i], cold, env, dt);
        }
    }

    /// <summary>
    /// Step 1's look (parallel by blocks of slots, <see cref="Prepare"/>): each slot reads only its own state, its ragdoll and its carrier's
    /// animation, none of which another slot's <see cref="SetUp"/> changes, and writes only its own entry, so the result does not depend on the
    /// thread count.
    /// </summary>
    void PrepareAll(World world, int count)
    {
        MakeRoom(count);
        world.ParallelFor((count + SlotsPerJob - 1) / SlotsPerJob,
            job => CollectSlowWorldChunk(world, job * SlotsPerJob, Math.Min(count, (job + 1) * SlotsPerJob)));
    }

    /// <summary>
    /// One slot's look: whether it is set up this tick, the parts it wants, its carried hang and, for a ragdoll keeping its mask, its pins' pose.
    /// Reads only; thread-safe against the other slots' looks.
    /// </summary>
    Prepared Prepare(World world, int i)
    {
        var table = world.Characters;
        var next = table.Next;
        if (!next[i].Alive || table.Cold(i) is not { } cold) return default;

        // The far cadence (World.Steps): a far character skipped this tick is left as it is, unless its ragdoll is moving (its pins follow the
        // animation every physics step).
        var id = table.IdOf(i);
        _ragdolls.TryGetValue(id, out var r);
        if (!world.Steps(i) && !(r is { Frozen: false } && r.Mask != RagdollPart.None) && _proxies?.IsMoving(id) != true) return default;

        var attach = cold.CarriedBy.IsNone ? null : cold.Remote is { } remote ? remote.Carry : AttachOf(table, cold);
        var wanted = WantedNear(world, i, cold, r);
        return new Prepared(true, wanted, attach, PinPose(r, cold, attach, next[i], wanted));
    }

    /// <summary>
    /// The pose <see cref="Pin"/> gives the pinned bodies of a ragdoll that keeps its mask and is not frozen; null for any other (a mask change
    /// makes its pose in <see cref="Remask"/>, a frozen one pins nothing).
    /// </summary>
    RigidTransform[]? PinPose(Ragdoll? r, CharacterCold cold, CarryAttach? attach, in CharacterHot hot, RagdollPart wanted)
    {
        if (r is null || r.Frozen || r.Mask == RagdollPart.None || wanted != r.Mask || !r.Dynamic.Any(d => !d)) return null;

        return Animated(r, cold, Placement(r, cold.CarriedBy.IsNone, attach, hot));
    }

    /// <summary>
    /// Step 1 for one character, serial in slot order after its look (<see cref="Prepare"/>): the build of a new ragdoll (within the tick's
    /// budgets), its mask and its pins.
    /// </summary>
    void SetUp(World world, int i, IRagdollEnvironment env, float dt, long tick, ref int tilesLeft, ref int startsLeft)
    {
        var prepared = _prepared[i];
        _prepared[i] = default;
        if (!prepared.Ready) return;

        // A server's whole body is a root proxy; its limbs' and the carried body's ragdolls are the replicas' alone.
        if (_proxies is { } proxies)
        {
            if (proxies.SetUp(world, i, prepared.Wanted, _options is { AdvancedRagdolls: true })) return;

            prepared = prepared with { Wanted = RagdollPart.None };
        }

        var table = world.Characters;
        var next = table.Next;
        var cold = table.Cold(i)!;
        cold.CarryAttach = prepared.Attach;
        var id = table.IdOf(i);
        _ragdolls.TryGetValue(id, out var r);
        var wanted = prepared.Wanted;
        if (r is null && wanted == RagdollPart.None)
        {
            NoRagdoll(ref next[i], cold, env, dt);
            return;
        }

        float scale = ScaleOf(cold);
        bool thaw = r is { Frozen: true, Unloaded: true } && (wanted & RagdollPart.Whole) != 0 && (wanted & RagdollPart.CarryMode) == 0;
        if (!Budgeted(world, next[i].Position, cold, r, wanted, thaw, scale, env, tick, ref tilesLeft, ref startsLeft))
        {
            // A carried or limb ragdoll transitioning to whole-body in an unloaded zone cannot start falling yet; drop it instead of leaving it
            // stepping unpinned every tick until the zone loads.
            if (r is not null && (r.Mask & RagdollPart.Whole) == 0 && !ZoneLoaded(world, next[i].Position))
            {
                Destroy(r);
                _order.Remove(id);
            }
            return;
        }

        // Meitou (BodyOptions.AdvancedRagdolls): a new whole-body ragdoll goes on as the character moved, pushed by the blow that put it down
        // (CombatSystem.Knockdown), else as it moved last tick.
        bool advanced = _options is { AdvancedRagdolls: true };
        var blow = BlowOf(cold, table.Previous[i].Velocity, advanced);
        cold.Blow = null;
        cold.Strike = null;
        var restore = TakeSaved(cold, r, wanted);
        r ??= NewRagdoll(id, cold, scale);
        if (r is null) return;

        // Struck by a moving obstacle: its bodies start inside it, and pass through it a moment so that they keep their throw.
        if (blow.Strike is { Obstacle.IsNone: false } struck) (r.PassObstacle, r.PassUntil) = (_obstacles?.HandleOf(struck.Obstacle) ?? 0, tick + PassTicks);

        if (r.CutOffTicks >= PutBackTicks)
        {
            PutBack(r);
            blow = default;
        }

        var placement = Placement(r, cold, next[i]);
        var animated = wanted != r.Mask
            ? Remask(world, r, cold, ref next[i], wanted, placement, restore, blow, advanced, env)
            : prepared.Animated;
        if (r.Mask == RagdollPart.None) return;

        if (thaw && r.Frozen && r.Unloaded)
            Rebuild(r, r.Mask, (RigidTransform[])r.Pose.Clone(), default, advanced, world.Seed, IsIndoors(world, r.Definition.RootAt(r.Pose)));

        Settle(world, r, cold, placement, animated, advanced, env, dt, tick, ref tilesLeft);
    }

    /// <summary>
    /// The height above the feet a character without a ragdoll is met at by a strike (world units: its hips).
    /// </summary>
    const float StruckHeight = 9;

    /// <summary>
    /// Step 1 for a character without a ragdoll this tick: its saved ragdoll and blow are dropped, a pending strike becomes its launch, and it
    /// slides (<see cref="Slide"/>).
    /// </summary>
    static void NoRagdoll(ref CharacterHot hot, CharacterCold cold, IRagdollEnvironment env, float dt)
    {
        if (cold.Save is not null) cold.Save.Ragdoll = null;
        cold.Blow = null;
        if (cold.Strike is { } strike) cold.Launch ??= strike.Hit(hot.Position + new Vector3(0, StruckHeight, 0), Vector3.Zero, 0);
        cold.Strike = null;
        Slide(ref hot, cold, env, dt);
    }

    /// <summary>
    /// The start of a new whole-body ragdoll: a strike's (<see cref="CharacterCold.Strike"/>, whatever the options) on the character's motion of the
    /// last tick, <paramref name="motion"/>; else, with advanced ragdolls, the blow that put it down or that motion; else at rest.
    /// </summary>
    internal static RagdollBlow BlowOf(CharacterCold cold, Vector3 motion, bool advanced)
    {
        if (cold.Strike is { } strike) return new RagdollBlow(motion, Vector3.Zero, null) { Strike = strike };

        return !advanced ? default : cold.Blow ?? new RagdollBlow(motion, Vector3.Zero, null);
    }

    /// <summary>
    /// The rest of step 1 for a ragdoll with a mask: its hang, a pending launch, its tone, its pins (to <paramref name="animated"/>, else the
    /// animation's pose now) and the ground tiles round it.
    /// </summary>
    void Settle(World world, Ragdoll r, CharacterCold cold, Matrix4x4 placement, RigidTransform[]? animated, bool advanced, IRagdollEnvironment env,
        float dt, long tick, ref int tilesLeft)
    {
        r.HungIn = (r.Mask & RagdollPart.CarryMode) != 0 ? placement : null;
        if (cold.Launch is { } launch)
        {
            cold.Launch = null;
            if ((r.Mask & RagdollPart.Whole) != 0 && (r.Mask & RagdollPart.CarryMode) == 0)
                Launch(world, r, launch, advanced, world.Seed);
        }

        if (!r.Frozen && ToneOf(cold, r.Mask, advanced) is var tone && tone != r.Tone) SetTone(r, tone);
        if (!r.Frozen && r.Dynamic.Any(d => !d)) Pin(r, animated ?? Animated(r, cold, placement));
        if (!r.Frozen) _physics.Tiles.Cover(r.Definition.RootAt(r.Pose), TileReach * r.Scale, env, tick, ref tilesLeft);
    }

    /// <summary>
    /// The parts a character wants ragdolled now: none past the limb reach from the eye for limbs only, none without a ragdoll file.
    /// </summary>
    RagdollPart WantedNear(World world, int i, CharacterCold cold, Ragdoll? r)
    {
        var next = world.Characters.Next;

        // The look's ragdoll file asked only of a character that wants one (two cache lookups per standing character every tick were most of this
        // loop in a big battle).
        var wanted = cold.Appearance is null ? RagdollPart.None : Wanted(cold);
        cold.RagdollView = RagdollView.Wanting(cold.RagdollView, wanted);   // what a replica runs its own ragdoll for: before the cull and the file
        bool limbsOnly = wanted != RagdollPart.None && (wanted & ~RagdollPart.Limbs) == 0;
        if (limbsOnly && _proxies is null && BeyondLimbReach(world, next[i].Position, r)) wanted = RagdollPart.None;

        if (wanted != RagdollPart.None && !HasRagdoll(cold)) wanted = RagdollPart.None;

        return wanted;
    }

    /// <summary>
    /// Whether a limb at <paramref name="at"/> is too far to dangle (<see cref="LimbReach"/>, 10 % more for one already dangling): from the
    /// camera (<see cref="World.ViewPosition"/>; never without one), on a dedicated server (<see cref="WorldSettings.Server"/>) from the nearest
    /// character of a human faction, as it has no camera of its own to see from.
    /// </summary>
    bool BeyondLimbReach(World world, Vector3 at, Ragdoll? r)
    {
        float reach = r is { Mask: not RagdollPart.None } ? LimbReach * 1.1f : LimbReach;
        if (world.Settings.Server is not null) return !_limbAnchors.Within(world, at, reach);

        return world.ViewPosition is { } eye && Vector3.DistanceSquared(at, eye) > reach * reach;
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies in a loaded zone (always true when the world has no active-zone filter).
    /// </summary>
    internal static bool ZoneLoaded(World world, Vector3 at) =>
        world.ActiveZones is not { } loaded || loaded.Contains(Data.World.WorldLayout.ZoneOf(at.X, at.Z));

    /// <summary>
    /// Whether a ragdoll may start or change now: a whole body about to fall takes one of the tick's builds and the ground under it, and waits
    /// while its zone is not loaded (<see cref="World.ActiveZones"/>); false holds it to a later tick.
    /// </summary>
    bool Budgeted(World world, Vector3 at, CharacterCold cold, Ragdoll? r, RagdollPart wanted, bool thaw, float scale, IRagdollEnvironment env,
        long tick, ref int tilesLeft, ref int startsLeft)
    {
        // A whole body about to fall needs its zone loaded, the ground under it and one of the tick's builds (TileBudget, StartBudget: past them it
        // starts next tick, its blow and saved pose kept); a settled frozen saved one needs none, and a get-up, a limb's dangle or a lift never waits.
        bool falls = (wanted & RagdollPart.Whole) != 0 && (wanted & RagdollPart.CarryMode) == 0;
        bool fell = r is not null && (r.Mask & RagdollPart.Whole) != 0 && (r.Mask & RagdollPart.CarryMode) == 0;
        bool settledSave = cold.Save?.Ragdoll is { Frozen: true, Age: >= FreezeEarliest } saved
            && Rests(env, saved.Pose, null, buildings: false, IsIndoors(world, at));
        bool starts = falls && (!fell && !settledSave || thaw);
        if (starts)
        {
            if (!ZoneLoaded(world, at)) return false;
            if (startsLeft <= 0) return false;
            if (!_physics.Tiles.Covered(at, TileReach * scale))
            {
                if (tilesLeft <= 0) return false;
                _physics.Tiles.Cover(at, TileReach * scale, env, tick, ref tilesLeft);
                if (!_physics.Tiles.Covered(at, TileReach * scale)) return false;
            }

            startsLeft--;
        }

        return true;
    }

    /// <summary>
    /// The ragdoll a save holds for the character (Saving.RagdollSave), taken the first time it is seen; kept to restore only when it starts as a
    /// whole body.
    /// </summary>
    static SavedRagdoll? TakeSaved(CharacterCold cold, Ragdoll? r, RagdollPart wanted)
    {
        SavedRagdoll? restore = null;
        if (cold.Save is { Ragdoll: { } saved })
        {
            cold.Save.Ragdoll = null;
            if (r is null && (wanted & RagdollPart.Whole) != 0) restore = saved;
        }

        return restore;
    }

    /// <summary>
    /// Where a root proxy starts (<see cref="RootProxies"/>): the root body's centre in the character's animated pose at its place, as a new
    /// ragdoll's bodies would start, and how high the root rests over a surface; null when its look has no ragdoll definition.
    /// </summary>
    RootProxies.ProxyStart? ProxyStartOf(CharacterCold cold, CharacterHot hot)
    {
        if (cold.Appearance is not { } look || _rigs.For(look) is not { } setup) return null;

        float scale = ScaleOf(cold);
        if (DefinitionOf(look, setup.Rig, scale) is not { } definition) return null;

        var detached = new Ragdoll { Id = cold.Id, Definition = definition, Setup = setup, Scale = scale };
        var animated = Animated(detached, cold, Placement(detached, true, null, hot));

        return new RootProxies.ProxyStart(definition.RootAt(animated), Reach(definition.Bodies[definition.Root]), definition);
    }

    /// <summary>
    /// A new ragdoll for the character, registered; null when its look has no ragdoll definition.
    /// </summary>
    Ragdoll? NewRagdoll(CharacterId id, CharacterCold cold, float scale)
    {
        var setup = _rigs.For(cold.Appearance!)!;
        if (DefinitionOf(cold.Appearance!, setup.Rig, scale) is not { } definition) return null;
        var r = new Ragdoll { Id = id, Definition = definition, Setup = setup, Scale = scale,
            CarryBone = CarryBoneOf(cold.Appearance!, setup.Rig) };
        r.Pose = new RigidTransform[definition.Bodies.Length];
        _ragdolls[id] = r;
        _order.Add(id);

        return r;
    }

    /// <summary>
    /// A mask change: the get-up, the let-go, the rebuild (from a saved pose when one fits). Returns the animated pose if one was needed.
    /// </summary>
    RigidTransform[]? Remask(World world, Ragdoll r, CharacterCold cold, ref CharacterHot hot, RagdollPart wanted, Matrix4x4 placement,
        SavedRagdoll? restore, RagdollBlow blow, bool advanced, IRagdollEnvironment env)
    {
        // Getting up: the whole body leaves the ragdoll and blends back into the animation, facing from the root to the head (not when it is
        // laid in a bed or a cage, which places it).
        if ((r.Mask & RagdollPart.Whole) != 0 && (wanted & RagdollPart.Whole) == 0 && (wanted & RagdollPart.CarryMode) == 0
            && cold.InSomething == Locks.HeldState.None)
            StartGetUp(world, r, ref hot);

        bool restored = restore is not null && Fits(r.Definition, restore, hot.Position);
        RigidTransform[]? animated = null;
        if (!restored || cold.Remote is not null)
        {
            // A body let go of falls from where it hung: the carried pose re-placed upright at its new position would hang its trunk
            // through the floor (#327).
            bool letGo = (r.Mask & RagdollPart.CarryMode) != 0 && (wanted & RagdollPart.CarryMode) == 0;
            animated = Animated(r, cold, letGo && r.HungIn is { } hung ? hung : placement);
            if (cold.Remote is { } remote && (remote.StartAtRoot || r.PutBacks > 0) && (wanted & RagdollPart.Whole) != 0 && !r.InScene)
                animated = AtRoot(r, animated, remote.Position, env);
        }

        var initialPose = restored ? restore!.Pose : animated!;
        bool indoors = IsIndoors(world, r.Definition.RootAt(initialPose));
        if (!r.InScene) r.Insert = InsertOf(placement);

        // A settled pose comes back frozen with its age. An unsettled one settles again with the timers of a new ragdoll, as the original's
        // ragdoll made on load: its bodies start still, and with its saved age the first tick before a physics step (2x, 5x) froze it in the air
        // (#1388). So does a frozen one resting on nothing, frozen in the air before the falling test (#1574).
        if (restored && restore is { Frozen: true, Age: >= FreezeEarliest } && Rests(env, initialPose, r.Definition, buildings: true, indoors))
            RestoreSettled(r, wanted, restore, advanced, indoors);
        else
            Rebuild(r, wanted, initialPose, restored ? default : blow, advanced, world.Seed, indoors);

        if (restored) hot.Position = r.Definition.RootAt(r.Pose);   // a frozen one is never read back

        return animated;
    }

    /// <summary>
    /// Step 2: counts the moving ragdolls and steps the physics when a step is due.
    /// </summary>
    void Step(World world, float dt, float stepDt)
    {
        CollectStepBodies();

        // Meitou: the real time steps up until it makes a step of 1x (every tick at 1x, every 5th at 5x), so the physics costs per real second what
        // it does at 1x whatever the speed; a step costs about the same however short (Observed: 0.5 ms a tick for a few ragdolls at 1x and at 5x).
        _physicsDue = Moving > 0 ? _physicsDue + stepDt : 0;
        if (Moving > 0 && _physicsDue >= RagdollPhysics.StepOf(dt, 1) - 1e-5f)
        {
            foreach (var r in _stepBodies)
                if (!r.Frozen && r.Mask != RagdollPart.None) Buoy(world, r, _physicsDue);

            _obstacles?.Drive(_physicsDue);   // the moving obstacles swept to where they are now over the step, not put there
            DriveCarriedPins(_physicsDue);
            ClearTouches(world);
            DropUnfinite(world, "before");

            if (AwakeBodies < ThreadedBodies || world.Settings.Threads == 1) _physics.Step(_physicsDue);
            else _threads.Step(world, _physics, _physicsDue);

            DropUnfinite(world, "after");
            _physicsDue = 0;
        }
        else if (MovingCarried > 0)
        {
            CarrySkippedPins();
        }
    }

    /// <summary>
    /// Resolves each id once for all passes around the step. Frozen bodies on a moving obstacle and newly frozen bodies still need checking.
    /// </summary>
    void CollectStepBodies()
    {
        _stepBodies.Clear();
        (Moving, MovingCarried, MovingWhole, MovingLimbs) = (0, 0, 0, 0);
        foreach (var id in _order)
        {
            var r = _ragdolls[id];
            if (IsKnownFinite(r)) continue;

            _stepBodies.Add(r);
            if (r.Frozen || r.Mask == RagdollPart.None) continue;

            Moving++;
            if ((r.Mask & RagdollPart.CarryMode) != 0) MovingCarried++;
            else if ((r.Mask & RagdollPart.Whole) != 0) MovingWhole++;
            else MovingLimbs++;
        }
    }

    /// <summary>
    /// Drops each ragdoll with a body whose pose or velocity is not finite (<paramref name="when"/>: "before" or "after" the step). Bepu does not check
    /// its inputs: one such body corrupts its broad phase and constraint memory, and a later step reads past it (a crash in the island sleeper or the
    /// tree refit, the place depending on the scene). A step makes a body's new bounds only at the start of the next, so a value gone bad in a step is
    /// caught here before any is made from it. The ragdoll's bodies go and it is removed this tick; the character animates and a new ragdoll is built
    /// as for any other.
    /// </summary>
    void DropUnfinite(World world, string when)
    {
        foreach (var r in _stepBodies)
        {
            if (r.Bodies.Length == 0 || IsKnownFinite(r)) continue;

            if (Finite(r))
            {
                r.FoundFinite = r.Frozen;
                continue;
            }

            if (_unfinite.Add(r.Id))
            {
                Console.Error.WriteLine($"ragdoll   {world.Characters.NameOf(r.Id)}: a body's pose or velocity is not a number {when} the physics step; "
                    + "its ragdoll is dropped");
            }

            TakeOut(r);
            r.BlendLeft = 0;
        }
    }

    /// <summary>
    /// Whether <paramref name="r"/> needs no look: frozen, its bodies are kinematic with no velocity, so a step leaves them as they were last found.
    /// One frozen onto a moving obstacle is put anew each tick (<see cref="Ride"/>) and is always looked at.
    /// </summary>
    static bool IsKnownFinite(Ragdoll r) => r is { Frozen: true, FoundFinite: true, Carrier: 0 };

    /// <summary>
    /// Whether every body of <paramref name="r"/> in the scene has a finite pose and velocity.
    /// </summary>
    bool Finite(Ragdoll r)
    {
        foreach (var handle in r.Bodies)
            if (handle is { } h && !Finite(_physics.Simulation.Bodies.GetBodyReference(h))) return false;

        return true;
    }

    /// <summary>
    /// Whether <paramref name="body"/>'s position, orientation and velocities are all finite.
    /// </summary>
    internal static bool Finite(BodyReference body)
    {
        var pose = body.Pose;
        var velocity = body.Velocity;
        var turn = pose.Orientation;
        return Finite(pose.Position) && Finite(velocity.Linear) && Finite(velocity.Angular) && float.IsFinite(turn.X + turn.Y + turn.Z + turn.W);
    }

    /// <summary>
    /// Whether all three components of <paramref name="v"/> are finite (their sum is not when any is NaN or infinite).
    /// </summary>
    static bool Finite(Vector3 v) => float.IsFinite(v.X + v.Y + v.Z);

    /// <summary>
    /// Step 3: the poses back, the whole body's position, freezing and publishing.
    /// </summary>
    void PosesBack(World world, IRagdollEnvironment env, float dt)
    {
        var table = world.Characters;
        foreach (var id in _order)
        {
            var r = _ragdolls[id];
            if (!table.TryResolveNext(id, out int slot)) continue;
            ref var hot = ref table.Next[slot];
            var cold = table.Cold(slot)!;
            FrozenByObstacles(world, r, ref hot);
            if (cold.Remote is { } remote) Tether(r, remote, cold, env);
            if (r.Mask != RagdollPart.None && !r.Frozen)
            {
                bool indoors = (r.Mask & RagdollPart.CarryMode) == 0 && IsIndoors(world, r.Definition.RootAt(r.Pose));
                Surface(r, env, indoors);
                ReadBack(r);
                ReadTouches(r);

                // In water the freeze timer runs at half speed (with the buoyancy, Buoy).
                r.Age += Afloat(world, r) ? dt * 0.5f : dt;
                if ((r.Mask & RagdollPart.Whole) != 0)
                {
                    var root = r.Definition.RootAt(r.Pose);
                    indoors = (r.Mask & RagdollPart.CarryMode) == 0 && IsIndoors(world, root);
                    float ground = env.GroundHeight(root.X, root.Z, root.Y);

                    // A root far under the ground is lifted back onto it (FUN_1407d4470: more than 200 below), and frozen, unless inside a
                    // building or cut room.
                    if (!indoors && root.Y < ground - 200 && !env.IsInsideCutInterior(root))
                    {
                        Shift(r, new Vector3(0, ground + 2 - root.Y, 0));
                        Freeze(r);
                    }
                    // At once when the terrain tile under it is not loaded (FUN_1405b8180 -> FUN_1407d1f70): a zone outside the active set, or off
                    // the grid; marked so it thaws and finishes settling once that zone loads again.
                    else if (!ZoneLoaded(world, root))
                    {
                        Freeze(r);
                        r.Unloaded = true;
                    }
                    else if (Settles(r, env, root, indoors)) Freeze(r);
                    hot.Position = r.Definition.RootAt(r.Pose);
                    hot.Velocity = Vector3.Zero;
                    if (cold.CarriedBy.IsNone) StandOn(cold, ground);
                }
            }

            if (r.BlendLeft > 0) r.BlendLeft = MathF.Max(0, r.BlendLeft - dt);
            if (r.Mask == RagdollPart.None && r.BlendLeft <= 0) { Destroy(r); continue; }
            var placement = cold.Remote is { } shown ? RemotePlacement(r, cold, shown) : Placement(r, cold, hot);
            if (!r.Frozen || r.BlendLeft > 0 || r.Published is null || placement != r.PublishedIn)
                (r.Published, r.PublishedIn) = (Build(r, placement), placement);
        }
    }

    /// <summary>
    /// A ragdolled body's water state comes from a ground-height probe below it, not from its pose (<c>Character::threadedUpdatePeriodic</c>
    /// <c>FUN_1405d00b0</c>, <b>Verified</b>): the ray's hit height above 0 is stored as the stand height (<see cref="CharacterCold.StandHeight"/>, a
    /// miss keeps the last), which the water-state function <c>FUN_1405c7fd0</c> reads. The probe is the environment's ground height (terrain or the
    /// building floor near the body, as <see cref="IRagdollEnvironment"/> answers; the original's indoor/outdoor ray masks are folded into it). A
    /// carried body takes its carrier's state instead (<see cref="WeatherSystem"/>).
    /// </summary>
    internal static void StandOn(CharacterCold cold, float ground)
    {
        if (ground > 0) cold.StandHeight = ground;
        if (cold.Race is { } race && cold.StandHeight > 0) cold.WaterState = (byte)Bodies.Speed.WaterState(cold.StandHeight, 1, race.Swims);
    }

    /// <summary>
    /// The character's drawn placement: position, facing (a carried body's on its carrier's shoulder: <see cref="CarryPose"/>), size; the renderer's
    /// world matrix.
    /// </summary>
    static Matrix4x4 Placement(Ragdoll r, CharacterCold cold, in CharacterHot hot) => Placement(r, cold.CarriedBy.IsNone, cold.CarryAttach, hot);

    /// <summary>
    /// <see cref="Placement(Ragdoll, CharacterCold, in CharacterHot)"/> of a body that is carried or not (<paramref name="free"/>) and hangs on
    /// <paramref name="attach"/> when carried.
    /// </summary>
    static Matrix4x4 Placement(Ragdoll r, bool free, CarryAttach? attach, in CharacterHot hot)
    {
        if (free) return CharacterRigs.Placement(r.Setup, hot.Position, hot.Yaw, r.Scale);
        var (at, rotation) = (attach ?? CarryPose.Fallback).World(hot.Position, hot.Yaw);
        return CharacterRigs.Placement(r.Setup, at, rotation, r.Scale);
    }

    /// <summary>
    /// Where a carried body hangs: on its carrier's attach bone as the carrier's animation poses it now; null without the carrier's skeleton or that
    /// bone.
    /// </summary>
    CarryAttach? AttachOf(CharacterTable table, CharacterCold cold)
    {
        if (!table.TryResolveNext(cold.CarriedBy, out int slot) || table.Cold(slot) is not { Appearance: { } look } carrier
            || _rigs.For(look) is not { } setup)
            return null;

        if (setup.Rig.Handle(CarrySystem.AttachBone) is not int bone) return null;
        var scratch = setup.Rig.Rent();
        try
        {
            PoseDerived(scratch, setup, carrier);
            var at = scratch.DerivedPosition[bone] - new Vector3(0, setup.GroundOffset, 0);
            var turned = scratch.DerivedRotation[bone];
            if (cold.Appearance is { } body && _rigs.For(body) is { Animal: true } animal)
                return AnimalAttach(cold, body, animal, at, Quaternion.Normalize(turned * setup.Rig.BindRotationInverse[bone]))?.On(at, turned);

            return CarryPose.Attach(at, turned, CarryPose.Height01(cold.Appearance)).On(at, turned);
        }
        finally
        {
            setup.Rig.Return(scratch);
        }
    }

    /// <summary>
    /// A carried animal's node, placed so that the body of its carry bone sits at <paramref name="at"/> turned by <paramref name="rotation"/>: the
    /// carrier's attach bone and its turn from the binding pose, the original's pin of that body (docs/game/ragdolls.md "Bodies: kinematic or
    /// simulated"); its other bodies hang from it. Null without the body.
    /// </summary>
    CarryAttach? AnimalAttach(CharacterCold cold, CharacterAppearance look, CharacterPoseSetup setup, Vector3 at, Quaternion rotation)
    {
        float scale = ScaleOf(cold);
        if (DefinitionOf(look, setup.Rig, scale) is not { } definition || CarryBoneOf(look, setup.Rig) is not (>= 0 and var bone)) return null;
        if (definition.BodyOfBone[bone] is not (>= 0 and var b)) return null;
        var scratch = setup.Rig.Rent();
        try
        {
            PoseDerived(scratch, setup, cold);

            // The pin places the actor, which has no rotation of its own; the body is its shape, at the shape's pose on it.
            var bind = definition.Bodies[b].Bind;
            var onActor = new RigidTransform(bind.Position - definition.Bodies[b].Actor, bind.Rotation);
            var target = onActor.Then(new RigidTransform(at, rotation));
            var boneInModel = new RigidTransform(scratch.DerivedPosition[bone] * scale, scratch.DerivedRotation[bone]);
            var body = definition.Bodies[b].BoneInBody.Inverse().Then(boneInModel);
            var turn = Quaternion.Normalize(target.Rotation * Quaternion.Inverse(body.Rotation));
            return new CarryAttach(target.Position - Vector3.Transform(body.Position, turn), turn);
        }
        finally
        {
            setup.Rig.Return(scratch);
        }
    }

    /// <summary>
    /// The ragdoll's size: an animal's age-lerped size, 1 for a person.
    /// </summary>
    static float ScaleOf(CharacterCold cold) =>
        cold.Remote is { } remote ? remote.Scale : cold is { Fighter.IsAnimal: true, Medical: { } size } ? size.ScaleK : 1;

    /// <summary>
    /// The animation layers playing on the character: the animation system's, or those a replica's shadow of it was given.
    /// </summary>
    IReadOnlyList<AnimationLayer> LayersOf(CharacterCold cold)
    {
        if (cold.Remote is { } remote) return remote.Layers;

        return cold.Animation is { } animation && _animations is not null ? _animations.Publish(animation, []) : [];
    }

    /// <summary>
    /// Poses <paramref name="scratch"/> as the character's animation and its fixed posture layers do now (model space).
    /// </summary>
    void PoseDerived(PoseScratch scratch, CharacterPoseSetup setup, CharacterCold cold)
    {
        var layers = new List<ActiveLayer>();
        foreach (var (def, time) in setup.Fixed) layers.Add(new ActiveLayer(def, time, 1));
        foreach (var layer in LayersOf(cold))
        {
            if (setup.Rig.Layer(_rigs.Database, layer.Name, layer.RecordId, setup.Animal) is { } def)
                layers.Add(new ActiveLayer(def, MathF.Max(layer.Time, 0), layer.Weight) { Loops = layer.Loops });
        }

        scratch.PoseDerived(setup.Shape, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(layers));
    }

    /// <summary>
    /// Whether a saved ragdoll belongs to this one: a pose for each body, its root where the character stands (a platoon that travelled since moves
    /// its characters). Saves made before the root followed the actor's origin hold the root shape's centre as the character's place; either fits.
    /// </summary>
    internal static bool Fits(RagdollDefinition definition, SavedRagdoll saved, Vector3 at)
    {
        if (saved.Pose.Length != definition.Bodies.Length) return false;
        return Near(definition.RootAt(saved.Pose), at) || Near(saved.Pose[definition.Root].Position, at);
    }

    /// <summary>
    /// Whether <paramref name="root"/> is within 20 units of <paramref name="at"/> on the ground plane and 50 in height.
    /// </summary>
    static bool Near(Vector3 root, Vector3 at) =>
        Vector2.DistanceSquared(new Vector2(root.X, root.Z), new Vector2(at.X, at.Z)) <= 20 * 20 && MathF.Abs(root.Y - at.Y) <= 50;

    /// <summary>
    /// A whole-body ragdoll's state for a save (<see cref="RagdollSave"/>); null when the character has none or only a carried or limb ragdoll.
    /// </summary>
    public SavedRagdoll? SaveState(CharacterId id) =>
        _ragdolls.TryGetValue(id, out var r) && (r.Mask & RagdollPart.Whole) != 0 && (r.Mask & RagdollPart.CarryMode) == 0 && r.Pose.Length > 0
            ? new SavedRagdoll(r.Frozen && !r.Unloaded, r.Age, (RigidTransform[])r.Pose.Clone())
            : null;

    /// <summary>
    /// Every body's pose where the character's animation puts its bone now, in world space.
    /// </summary>
    RigidTransform[] Animated(Ragdoll r, CharacterCold cold, Matrix4x4 placement)
    {
        var rig = r.Setup.Rig;
        var scratch = rig.Rent();
        try
        {
            PoseDerived(scratch, r.Setup, cold);
            var turn = TurnOf(placement);
            var bodies = r.Definition.Bodies;
            var poses = new RigidTransform[bodies.Length];
            for (int b = 0; b < bodies.Length; b++)
            {
                int h = bodies[b].Bone;
                var bone = new RigidTransform(Vector3.Transform(scratch.DerivedPosition[h], placement),
                    Quaternion.Normalize(turn * scratch.DerivedRotation[h]));
                poses[b] = bodies[b].BoneInBody.Inverse().Then(bone);
            }

            return poses;
        }
        finally
        {
            rig.Return(scratch);
        }
    }

    /// <summary>
    /// Which bodies a mask simulates (docs/game/ragdolls.md, "Bodies: kinematic or simulated").
    /// </summary>
    static bool Simulates(Ragdoll r, RagdollPart mask, RagdollBody body)
    {
        if ((mask & RagdollPart.Whole) != 0) return true;
        string n = body.Name;
        if ((mask & RagdollPart.CarryMode) != 0)
        {
            if (r.Setup.Animal) return body.Bone != r.CarryBone;
            return n is "Bip01 L Forearm" or "Bip01 R Forearm" or "Bip01 Head";
        }

        return (mask & RagdollPart.LeftArm) != 0 && n is "Bip01 L UpperArm" or "Bip01 L Forearm"
            || (mask & RagdollPart.RightArm) != 0 && n is "Bip01 R UpperArm" or "Bip01 R Forearm"
            || (mask & RagdollPart.LeftLeg) != 0 && n is "Bip01 L Thigh" or "Bip01 L Calf"
            || (mask & RagdollPart.RightLeg) != 0 && n is "Bip01 R Thigh" or "Bip01 R Calf"
            || (mask & RagdollPart.Head) != 0 && n is "Bip01 Head" or "Bip01 Neck";
    }

    /// <summary>
    /// A new whole ragdoll already at rest needs just the colliders left by <see cref="Freeze"/>. Its mask still simulates every body when woken.
    /// </summary>
    void RestoreSettled(Ragdoll r, RagdollPart mask, SavedRagdoll saved, bool soft, bool indoors)
    {
        (r.Mask, r.Soft, r.Age, r.Frozen) = (mask, soft, saved.Age, true);
        r.Dynamic = new bool[r.Pose.Length];
        Array.Fill(r.Dynamic, true);
        saved.Pose.CopyTo(r.Pose, 0);

        LiftOutOfGround(r, indoors);
        AddBodies(r, indoors);
        _restoredAtRest.Add(r);

        // Freeze leaves the frame of a joint to the world in the scene, even after removing the joint.
        if (r.Definition.WorldJoints.Length != 0) SideOf(r, -1);
    }

    /// <summary>
    /// Put only freshly added, unconnected kinematics to sleep before the first step. A contact can wake one as usual. Sleeping an
    /// established collider could put another body's whole contact island to sleep, so this never applies to a body frozen in play.
    /// </summary>
    void SleepRestored()
    {
        if (_restoredAtRest.Count == 0) return;

        var simulation = _physics.Simulation;
        var indices = new QuickList<int>(_restoredAtRest.Count, _physics.Pool);
        try
        {
            foreach (var r in _restoredAtRest)
            {
                if (!r.Frozen) continue;   // already launched again

                foreach (var body in r.Bodies)
                {
                    if (body is not { } handle) continue;

                    ref var location = ref simulation.Bodies.HandleToLocation[handle.Value];
                    if (location.SetIndex == 0) indices.Add(location.Index, _physics.Pool);
                }
            }

            if (indices.Count > 0) simulation.Sleeper.Sleep(ref indices, deterministic: true);
        }
        finally
        {
            indices.Dispose(_physics.Pool);
            _restoredAtRest.Clear();
        }
    }

    /// <summary>
    /// Replaces the bodies for <paramref name="mask"/>: simulated bodies, and pinned (kinematic) ones joined to them. A body that was in the scene
    /// keeps its pose and velocity, a new one starts at the animated pose at rest (the game starts from the animated pose with no velocity and no hit
    /// impulse). Meitou: a new body of a whole (not carried) ragdoll starts at <paramref name="start"/>'s velocity (<see cref="StartVelocity"/>);
    /// with <paramref name="soft"/> its joints get soft limits (<see cref="AddJoint"/>).
    /// </summary>
    void Rebuild(
        Ragdoll r, RagdollPart mask, RigidTransform[] animated, RagdollBlow start = default, bool soft = false, ulong seed = 0, bool indoors = false)
    {
        if ((mask & RagdollPart.Whole) == 0 || (mask & RagdollPart.CarryMode) != 0) start = default;
        var struck = Struck(r, start.Bone);
        var bodies = r.Definition.Bodies;
        var velocities = new BodyVelocity[bodies.Length];
        var keep = new bool[bodies.Length];
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is not { } handle) continue;

            var body = _physics.Simulation.Bodies.GetBodyReference(handle);
            r.Pose[b] = new RigidTransform(body.Pose.Position, body.Pose.Orientation);
            velocities[b] = body.Velocity;
            keep[b] = r.Dynamic[b] && (mask & RagdollPart.CarryMode) == 0;
        }

        Clear(r);
        r.Mask = mask;
        r.Frozen = false;
        r.Unloaded = false;
        r.Carrier = 0;
        r.Soft = soft;
        if (mask == RagdollPart.None) return;
        (r.Age, r.WindowStart) = (0, FreezeEarliest);

        // A simulated body carries on from where it was simulated (a body dropped from the shoulder falls from there); anything else starts from
        // the animation, and so does everything when the body is lifted onto a shoulder.
        r.Dynamic = new bool[bodies.Length];
        for (int b = 0; b < bodies.Length; b++)
        {
            r.Dynamic[b] = Simulates(r, mask, bodies[b]);
            keep[b] &= r.Dynamic[b];
            if (!keep[b]) r.Pose[b] = animated[b];
        }

        LiftOutOfGround(r, indoors);
        for (int b = 0; b < bodies.Length; b++)
        {
            if (keep[b]) continue;

            velocities[b] = StartVelocity(r, b, start, struck, seed);
            if (start.Strike is { } strike)
                velocities[b].Linear = strike.Hit(r.Pose[b].Position, velocities[b].Linear, Thickness(bodies[b]));
        }

        var needed = (bool[])r.Dynamic.Clone();
        foreach (var j in r.Definition.Joints)
            if (r.Dynamic[j.A] || r.Dynamic[j.B]) needed[j.A] = needed[j.B] = true;
        AddBodies(r, indoors, velocities, needed);

        foreach (var j in r.Definition.Joints)
            if (r.Dynamic[j.A] || r.Dynamic[j.B]) AddJoint(r, j);
        foreach (var j in r.Definition.WorldJoints)
            if (r.Dynamic[j.A < 0 ? j.B : j.A]) AddJoint(r, j);
    }

    /// <summary>
    /// A whole body that starts in the ground (a foot on a slope, a crawling or dropped character: the animated pose is not clipped to the
    /// terrain) is lifted out of it as one, as the game snaps a new ragdoll up to the terrain: the ground is a one-sided mesh, and a body that
    /// starts behind it has nothing to land on. Indoor bodies (group 4) ignore terrain and land on their building's floor instead.
    /// </summary>
    void LiftOutOfGround(Ragdoll r, bool indoors)
    {
        if (indoors || (r.Mask & RagdollPart.Whole) == 0 || (r.Mask & RagdollPart.CarryMode) != 0) return;

        float lift = OutOfGround(_environment, r.Pose, r.Dynamic);
        if (lift <= 0) return;

        var by = new Vector3(0, lift, 0);
        r.Insert = r.Insert with { Position = r.Insert.Position + by };
        for (int b = 0; b < r.Pose.Length; b++) r.Pose[b] = r.Pose[b] with { Position = r.Pose[b].Position + by };
    }

    /// <summary>
    /// Adds the colliders for a live ragdoll's simulated and pinned bodies, or all of a frozen one's as still kinematics.
    /// </summary>
    void AddBodies(Ragdoll r, bool indoors, ReadOnlySpan<BodyVelocity> velocities = default, ReadOnlySpan<bool> needed = default)
    {
        var kinds = Shapes(r.Definition);
        bool bodyIndoors = indoors && (r.Mask & RagdollPart.CarryMode) == 0;
        r.Tag = _nextTag++;
        r.Bodies = new BodyHandle?[kinds.Length];
        for (int b = 0; b < kinds.Length; b++)
        {
            if (!needed.IsEmpty && !needed[b]) continue;

            var pose = r.Pose[b];
            var rigid = new RigidPose(pose.Position, pose.Rotation);
            var collidable = RagdollPhysics.Collidable(kinds[b].Shape);
            var activity = new BodyActivityDescription(0.01f);
            var description = !r.Frozen && r.Dynamic[b]
                ? BodyDescription.CreateDynamic(rigid, velocities[b], kinds[b].Inertia, collidable, activity)
                : BodyDescription.CreateKinematic(rigid, collidable, activity);
            var tag = new BodyTag { Ragdoll = r.Tag, Index = b, Joined = r.Definition.Joined[b], Indoors = bodyIndoors };
            r.Bodies[b] = _physics.AddBody(description, tag);
        }
    }

    /// <summary>
    /// The frame of a ragdoll's joints to the world: the placement's position and turn (its size is in the bodies' model-space anchors).
    /// </summary>
    static RigidTransform InsertOf(Matrix4x4 placement) => new(placement.Translation, TurnOf(placement));

    /// <summary>
    /// The placement's turn without its size: <see cref="Quaternion.CreateFromRotationMatrix"/> of a scaled matrix turns too far or too little (an
    /// animal's age-lerped size), so the turn comes from <see cref="Matrix4x4.Decompose"/>.
    /// </summary>
    static Quaternion TurnOf(Matrix4x4 placement)
    {
        Matrix4x4.Decompose(placement, out _, out var turn, out _);
        return Quaternion.Normalize(turn);
    }

    /// <summary>
    /// The scene body of side <paramref name="index"/> of a joint: the ragdoll's body, or for -1 the world, its <see cref="Ragdoll.Anchor"/> (made at
    /// <see cref="Ragdoll.Insert"/> the first time).
    /// </summary>
    BodyHandle SideOf(Ragdoll r, int index)
    {
        if (index >= 0) return r.Bodies[index]!.Value;
        if (r.Anchor is { } anchor) return anchor;

        var pose = new RigidPose(r.Insert.Position, r.Insert.Rotation);
        var description = BodyDescription.CreateKinematic(pose, default(CollidableDescription), new BodyActivityDescription(0.01f));
        r.Anchor = _physics.AddBody(description, new BodyTag { Ragdoll = r.Tag, Index = -1 });
        return r.Anchor.Value;
    }

    /// <summary>
    /// How far a new whole-body ragdoll must go up to have no body centre under the terrain (the lowest ends 0.25 above it); 0 when none is under it,
    /// or when it is more than <see cref="MaxLift"/> (a floor sunk into a hill, not a foot in a slope).
    /// </summary>
    internal static float OutOfGround(IRagdollEnvironment? environment, RigidTransform[] animated, bool[] dynamic)
    {
        if (environment is not { } env) return 0;
        float lift = 0;
        for (int b = 0; b < animated.Length; b++)
        {
            if (!dynamic[b]) continue;
            var p = animated[b].Position;
            float ground = env.GroundHeight(p.X, p.Z, p.Y);
            if (p.Y < ground) lift = MathF.Max(lift, ground + 0.25f - p.Y);
        }

        return lift <= MaxLift ? lift : 0;
    }

    /// <summary>
    /// A revolute joint's spring (docs/game/ragdolls.md "Joint springs"): a torque of stiffness x (angle - target) - damper x spin about the hinge,
    /// as the file's spring 1 sets it (the head's neck joint, 10000 with no damper). As a servo on the hinge angle with the frequency and damping
    /// ratio of that spring on the joint's moving mass: the inertia about the axis of the lighter body (a pinned body does not move; the other one
    /// does), omega = sqrt(k / I), ratio = damper / (2 sqrt(k I)).
    /// </summary>
    TwistServo HingeSpring(Ragdoll r, RagdollJoint j)
    {
        var shapes = Shapes(r.Definition);
        float Inertia(int body, Vector3 axis)
        {
            var inverse = shapes[body].Inertia.InverseInertiaTensor;
            float along = inverse.XX * axis.X * axis.X + inverse.YY * axis.Y * axis.Y + inverse.ZZ * axis.Z * axis.Z
                + 2 * (inverse.YX * axis.X * axis.Y + inverse.ZX * axis.X * axis.Z + inverse.ZY * axis.Y * axis.Z);
            return along > 1e-9f ? 1 / along : 1;
        }

        // The world (-1, a joint of WorldJoints) does not move.
        bool movesA = j.A >= 0 && r.Dynamic[j.A], movesB = j.B >= 0 && r.Dynamic[j.B];
        float inertia = movesA && movesB
            ? 1 / (1 / Inertia(j.A, j.AxisA) + 1 / Inertia(j.B, j.AxisB))
            : movesA ? Inertia(j.A, j.AxisA) : Inertia(j.B, j.AxisB);
        float omega = MathF.Sqrt(j.SpringStiffness / inertia);
        float ratio = j.SpringDamper / (2 * MathF.Sqrt(j.SpringStiffness * inertia));
        return new TwistServo
        {
            LocalBasisA = j.BasisA,
            LocalBasisB = j.BasisB,
            TargetAngle = j.SpringTarget,
            SpringSettings = new SpringSettings(omega / (2 * MathF.PI), ratio),
            ServoSettings = new ServoSettings(float.MaxValue, 0, float.MaxValue),
        };
    }

    /// <summary>
    /// Adds a joint's constraints: a hinge or a ball socket with its limits (and the soft ones), a hinge's spring, else a weld.
    /// </summary>
    void AddJoint(Ragdoll r, RagdollJoint j)
    {
        var a = SideOf(r, j.A);
        var b = SideOf(r, j.B);
        var solver = _physics.Simulation.Solver;
        var spring = new SpringSettings(30, 1);
        switch (j.Type)
        {
            case PhysicsJointType.Revolute:
                r.Joints.Add(solver.Add(a, b,
                    new Hinge { LocalOffsetA = j.OffsetA, LocalHingeAxisA = j.AxisA, LocalOffsetB = j.OffsetB, LocalHingeAxisB = j.AxisB,
                        SpringSettings = spring }));
                if (j.Limits)
                {
                    r.Joints.Add(solver.Add(a, b,
                        new TwistLimit { LocalBasisA = j.BasisA, LocalBasisB = j.BasisB, MinimumAngle = j.Low, MaximumAngle = j.High,
                            SpringSettings = spring }));
                }

                if (j.SpringStiffness > 0) r.Joints.Add(solver.Add(a, b, HingeSpring(r, j)));
                if (j.Limits && r.Soft)
                {
                    float band = SoftBand * (j.High - j.Low);
                    r.Joints.Add(solver.Add(a, b,
                        new TwistLimit { LocalBasisA = j.BasisA, LocalBasisB = j.BasisB, MinimumAngle = j.Low + band, MaximumAngle = j.High - band,
                            SpringSettings = SoftLimit }));
                }

                break;
            case PhysicsJointType.Spherical:
                r.Joints.Add(solver.Add(a, b, new BallSocket { LocalOffsetA = j.OffsetA, LocalOffsetB = j.OffsetB, SpringSettings = spring }));
                if (j.Limits)
                {
                    r.Joints.Add(solver.Add(a, b,
                        new SwingLimit { AxisLocalA = j.AxisA, AxisLocalB = j.AxisB, MaximumSwingAngle = j.Swing, SpringSettings = spring }));
                    r.Joints.Add(solver.Add(a, b,
                        new TwistLimit { LocalBasisA = j.BasisA, LocalBasisB = j.BasisB, MinimumAngle = j.Low, MaximumAngle = j.High,
                            SpringSettings = spring }));
                    if (r.Soft)
                    {
                        float band = SoftBand * (j.High - j.Low);
                        r.Joints.Add(solver.Add(a, b,
                            new SwingLimit { AxisLocalA = j.AxisA, AxisLocalB = j.AxisB, MaximumSwingAngle = j.Swing * (1 - SoftBand),
                                SpringSettings = SoftLimit }));
                        r.Joints.Add(solver.Add(a, b,
                            new TwistLimit { LocalBasisA = j.BasisA, LocalBasisB = j.BasisB, MinimumAngle = j.Low + band,
                                MaximumAngle = j.High - band, SpringSettings = SoftLimit }));
                    }
                }

                break;
            default:
                var ra = j.A >= 0 ? r.Definition.Bodies[j.A].Bind : RigidTransform.Identity;
                var rb = j.B >= 0 ? r.Definition.Bodies[j.B].Bind : RigidTransform.Identity;
                var relative = rb.Then(ra.Inverse());
                r.Joints.Add(solver.Add(a, b,
                    new Weld { LocalOffset = relative.Position, LocalOrientation = relative.Rotation, SpringSettings = spring }));
                break;
        }
    }

    /// <summary>
    /// The shapes and inertias of a definition's bodies (made once per definition).
    /// </summary>
    (TypedIndex Shape, BodyInertia Inertia)[] Shapes(RagdollDefinition definition)
    {
        if (_shapes.TryGetValue(definition, out var made)) return made;
        var all = _physics.Simulation.Shapes;
        made = new (TypedIndex, BodyInertia)[definition.Bodies.Length];
        for (int b = 0; b < made.Length; b++)
        {
            var body = definition.Bodies[b];
            switch (body.Type)
            {
                case PhysicsShapeType.Sphere:
                    var sphere = new Sphere(body.Size.X);
                    made[b] = (all.Add(sphere), sphere.ComputeInertia(body.Mass));
                    break;
                case PhysicsShapeType.Capsule:
                    var capsule = new Capsule(body.Size.X, body.Size.Y);
                    made[b] = (all.Add(capsule), capsule.ComputeInertia(body.Mass));
                    break;
                case PhysicsShapeType.Mesh:
                    var hull = new BepuPhysics.Collidables.ConvexHull(body.Hull, _physics.Pool, out _);
                    made[b] = (all.Add(hull), hull.ComputeInertia(body.Mass));
                    break;
                default:
                    var box = new Box(body.Size.X, body.Size.Y, body.Size.Z);
                    made[b] = (all.Add(box), box.ComputeInertia(body.Mass));
                    break;
            }

            if (!Finite(made[b].Inertia)) made[b] = StandIn(all, made[b].Shape, body);
        }

        return _shapes[definition] = made;
    }

    /// <summary>
    /// Whether a body of <paramref name="inertia"/> can be simulated: a shape of zero size in a mod's ragdoll file (a sphere or capsule of radius 0, a
    /// box thin along two axes) has an infinite or NaN inverse inertia, which turns its velocity to NaN in the first step.
    /// </summary>
    internal static bool Finite(BodyInertia inertia)
    {
        var t = inertia.InverseInertiaTensor;
        return float.IsFinite(inertia.InverseMass + t.XX + t.YX + t.YY + t.ZX + t.ZY + t.ZZ);
    }

    /// <summary>
    /// A sphere of the body's reach (at least <see cref="MinRadius"/>) in place of <paramref name="shape"/>, which is removed.
    /// </summary>
    (TypedIndex Shape, BodyInertia Inertia) StandIn(Shapes all, TypedIndex shape, RagdollBody body)
    {
        all.RemoveAndDispose(shape, _physics.Pool);
        float reach = Reach(body);
        var sphere = new Sphere(float.IsFinite(reach) ? MathF.Max(reach, MinRadius) : MinRadius);
        return (all.Add(sphere), sphere.ComputeInertia(body.Mass));
    }

    #endregion

    #region Advanced ragdolls (Meitou, BodyOptions.AdvancedRagdolls; docs/game/ragdolls.md "Advanced ragdolls (Meitou)")

    /// <summary>
    /// The relaxed pull a ragdoll's joints get: none (awake, or Faithful), the weak one of a dead body, the resting muscle tone of an unconscious
    /// one.
    /// </summary>
    internal enum Tone
    {
        /// <summary>
        /// No pull.
        /// </summary>
        None,
        /// <summary>
        /// The weak pull of a dead body.
        /// </summary>
        Dead,
        /// <summary>
        /// The resting muscle tone of an unconscious one.
        /// </summary>
        Unconscious
    }

    /// <summary>
    /// Soft limits: each limit gets an inner one this share of its range in from either end, a firm spring (20 Hz, critically damped) that stops
    /// the joint a quarter of its range short of the hard stop (engine choice). A weak overdamped one (5 Hz, ratio 3) lets a collapsing back creep
    /// into the file's lumbar and thoracic stops (docs/game/ragdolls.md "Rest poses of the spine").
    /// </summary>
    const float SoftBand = 0.25f;
    /// <summary>
    /// The spring of the soft limits (see <see cref="SoftBand"/>).
    /// </summary>
    static readonly SpringSettings SoftLimit = new(20, 1);
    /// <summary>
    /// The relaxed angle of a hinge: this share of the way from the binding pose (0) to the middle of its range (a knee bent about 50 degrees, an
    /// elbow about 45).
    /// </summary>
    const float RelaxedShare = 0.6f;
    /// <summary>
    /// The spin a blow's push gives an arm or a leg: rad/s per unit/s of push, at most this, scaled by a roll of 0.6 to 1.4.
    /// </summary>
    const float SpinPerPush = 0.15f, MaxPushSpin = 6;
    /// <summary>
    /// The share of a blow's push the other bodies take when one is struck (it takes the whole push), and at most this many times its own share of
    /// the body's mass.
    /// </summary>
    const float PushSpread = 0.4f, MaxFocusGain = 4;

    /// <summary>
    /// The tone of a whole or carried ragdoll; none for a conscious character's collapsed limbs (a broken limb hangs loose) or without advanced
    /// ragdolls.
    /// </summary>
    static Tone ToneOf(CharacterCold cold, RagdollPart mask, bool advanced)
    {
        if (!advanced || (mask & (RagdollPart.Whole | RagdollPart.CarryMode)) == 0) return Tone.None;
        if (cold.Remote is { } remote) return remote.Dead ? Tone.Dead : Tone.Unconscious;

        return cold.Medical is not { Incapacitated: true } medical ? Tone.None : medical.Dead ? Tone.Dead : Tone.Unconscious;
    }

    /// <summary>
    /// Sets the relaxed pull: a weak, capped servo on each joint's twist (the hinge angle) towards its relaxed angle (<see cref="RelaxedShare"/> of a
    /// hinge's mid-range; a shoulder's twist to its binding pose, its swing left to gravity), so a limp body drifts into a natural rest instead of
    /// floating to its limits. Gravity beats it. Not on a joint with the file's own spring (the head's).
    /// </summary>
    void SetTone(Ragdoll r, Tone tone)
    {
        foreach (var held in r.Relax) _physics.Simulation.Solver.Remove(held);
        r.Relax.Clear();
        r.Tone = tone;
        if (tone == Tone.None) return;
        var spring = tone == Tone.Dead ? new SpringSettings(0.8f, 1) : new SpringSettings(1.5f, 1);
        var servo = new ServoSettings(float.MaxValue, 0, (tone == Tone.Dead ? 12 : 40) * r.Scale);
        foreach (var j in r.Definition.Joints)
        {
            if (j.Type is not (PhysicsJointType.Revolute or PhysicsJointType.Spherical) || j.SpringStiffness > 0) continue;
            if (j.Type == PhysicsJointType.Revolute && !j.Limits) continue;
            if (r.Bodies[j.A] is not { } a || r.Bodies[j.B] is not { } b || !r.Dynamic[j.A] && !r.Dynamic[j.B]) continue;
            float target = j.Type == PhysicsJointType.Revolute ? Math.Clamp(RelaxedShare * (j.Low + j.High) / 2, j.Low, j.High) : 0;
            r.Relax.Add(_physics.Simulation.Solver.Add(a, b,
                new TwistServo { LocalBasisA = j.BasisA, LocalBasisB = j.BasisB, TargetAngle = target, SpringSettings = spring,
                    ServoSettings = servo }));
        }
    }

    /// <summary>
    /// A new body's start velocity: <paramref name="start"/>'s velocity, its arms and legs spun by the push (<see cref="Spin"/>). With a struck body
    /// (<see cref="Struck"/>) the others keep only <see cref="PushSpread"/> of the push and the struck one takes the whole push as an impulse on it
    /// alone (times the ragdoll's mass over its own, at most <see cref="MaxFocusGain"/>), so the body is thrown from the part that was hit and its
    /// joints carry the rest along. Uncapped: the physics holds every body to <see cref="RagdollPhysics.MaxSpeed"/>.
    /// </summary>
    static BodyVelocity StartVelocity(Ragdoll r, int b, RagdollBlow start, (int Body, float Gain) struck, ulong seed)
    {
        var linear = start.Velocity;
        if (struck.Body >= 0)
        {
            float share = b == struck.Body ? struck.Gain : PushSpread;
            linear += start.Push * (share - 1);
        }

        return new BodyVelocity(linear, Spin(r, r.Definition.Bodies[b].Name, b, start.Push, seed));
    }

    /// <summary>
    /// The body moving <paramref name="bone"/> (else its nearest ancestor's) and the ragdoll's mass over that body's, at most
    /// <see cref="MaxFocusGain"/>; body -1 when no bone is named or none of it moves.
    /// </summary>
    static (int Body, float Gain) Struck(Ragdoll r, string? bone)
    {
        var rig = r.Setup.Rig;
        if (bone is null || rig.Handle(bone) is not int h) return (-1, 0);
        while (h >= 0 && r.Definition.BodyOfBone[h] < 0) h = rig.Parent[h];
        if (h < 0) return (-1, 0);
        var bodies = r.Definition.Bodies;
        int body = r.Definition.BodyOfBone[h];
        float total = 0;
        foreach (var each in bodies) total += each.Mass;
        return (body, MathF.Min(total / bodies[body].Mass, MaxFocusGain));
    }

    /// <summary>
    /// The spin a blow's <paramref name="push"/> gives body <paramref name="b"/> (named <paramref name="name"/>) as it starts: the upper arms swing
    /// the way the push goes, the thighs against it (the feet held the ground), each by its own roll, so a body thrown back trails its arms and kicks
    /// its legs forward. Zero for other bodies or no push.
    /// </summary>
    static Vector3 Spin(Ragdoll r, string name, int b, Vector3 push, ulong seed)
    {
        var flat = new Vector3(push.X, 0, push.Z);
        float side = name is "Bip01 L UpperArm" or "Bip01 R UpperArm" ? 1 : name is "Bip01 L Thigh" or "Bip01 R Thigh" ? -1 : 0;
        if (side == 0 || flat.LengthSquared() < 1e-6f) return Vector3.Zero;
        float roll = 0.6f + 0.8f * Rng.Float(Rng.Hash(seed, Rng.Key(r.Id), RngPurpose.RagdollSpin, (ulong)b));
        float speed = MathF.Min(flat.Length() * SpinPerPush, MaxPushSpin) * roll;

        // A limb hanging down from its joint swings its far end along d when it turns about d x up.
        return Vector3.Normalize(Vector3.Cross(flat, Vector3.UnitY)) * (side * speed);
    }

    #endregion

    #region Bodies

    /// <summary>
    /// Drag of a slide (per second) and the flat speed below which it stops: a 30 u/s throw goes about 10 units.
    /// </summary>
    internal const float SlideDrag = 3, SlideStop = 0.5f;

    /// <summary>
    /// Distance (world units) past which a carried animal's pinned body teleports instead of sweeping over the physics step.
    /// </summary>
    const float PinTeleportDistance = 20;

    /// <summary>
    /// Sets the pinned bodies to the animated pose with no velocity, as the original does (<c>FUN_1407d1550</c> -> <c>FUN_1401a9ea0</c> /
    /// <c>FUN_1401a9f00</c>), except for a carried animal, whose pinned body is queued for <see cref="DriveCarriedPins"/> so it sweeps over the
    /// physics step instead of braking the hanging animal chain against a zero-velocity teleport while walking.
    /// </summary>
    void Pin(Ragdoll r, RigidTransform[] animated)
    {
        if ((r.Mask & RagdollPart.CarryMode) != 0 && r.Setup.Animal)
        {
            r.PinTarget = animated;
        }
        else
        {
            r.PinTarget = null;
            for (int b = 0; b < r.Bodies.Length; b++)
            {
                if (r.Bodies[b] is not { } handle || r.Dynamic[b]) continue;
                var body = _physics.Simulation.Bodies.GetBodyReference(handle);
                var target = animated[b];

                // The original sets the pose and zeroes both velocities (FUN_1407d1550 -> FUN_1401a9ea0 / FUN_1401a9f00): the joints see only the
                // position jump.
                body.Pose = new RigidPose(target.Position, target.Rotation);
                body.Velocity = default;
                if (!body.Awake) body.Awake = true;
            }
        }

        // Partial ragdolls are woken every frame (FUN_1407d3c00, wake 20).
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is { } handle && r.Dynamic[b] && _physics.Simulation.Bodies.GetBodyReference(handle) is { Awake: false } sleeping)
                sleeping.Awake = true;
        }
    }

    /// <summary>
    /// Just before a physics step of <paramref name="stepDt"/> seconds: sweeps each carried animal's pinned body to its latest
    /// <see cref="Ragdoll.PinTarget"/> by velocity over the step (teleports past <see cref="PinTeleportDistance"/>; zeroes velocity if no target was
    /// queued so a skipped tick never drifts).
    /// </summary>
    void DriveCarriedPins(float stepDt)
    {
        if (stepDt <= 0) return;
        const float maxDistSq = PinTeleportDistance * PinTeleportDistance;
        foreach (var r in _stepBodies)
        {
            if (r.Frozen || (r.Mask & RagdollPart.CarryMode) == 0 || !r.Setup.Animal) continue;
            var targets = r.PinTarget;
            r.PinTarget = null;
            if (targets is null)
            {
                for (int b = 0; b < r.Bodies.Length; b++)
                {
                    if (r.Bodies[b] is not { } handle || r.Dynamic[b]) continue;
                    _physics.Simulation.Bodies.GetBodyReference(handle).Velocity = default;
                }
                continue;
            }

            bool teleport = false;
            for (int b = 0; b < r.Bodies.Length; b++)
            {
                if (r.Bodies[b] is not { } handle || r.Dynamic[b]) continue;
                var pose = _physics.Simulation.Bodies.GetBodyReference(handle).Pose;
                if (Vector3.DistanceSquared(targets[b].Position, pose.Position) > maxDistSq) { teleport = true; break; }
            }

            for (int b = 0; b < r.Bodies.Length; b++)
            {
                if (r.Bodies[b] is not { } handle || r.Dynamic[b]) continue;
                var body = _physics.Simulation.Bodies.GetBodyReference(handle);
                var to = new RigidPose(targets[b].Position, targets[b].Rotation);
                if (teleport)
                {
                    body.Pose = to;
                    body.Velocity = default;
                }
                else
                {
                    body.Velocity = RagdollPhysics.DriveVelocity(body.Pose, to, stepDt);
                }

                if (!body.Awake) body.Awake = true;
            }
        }
    }

    /// <summary>
    /// On a tick where the real-time physics step is not due yet (<see cref="World.PhysicsSpeed"/> &gt; 1): shifts each carried animal's pinned and
    /// dynamic bodies by the pinned body's displacement this tick so the ragdoll keeps pace with the carrier instead of freezing behind on skipped
    /// ticks and hitting <see cref="RagdollPhysics.MaxSpeed"/> or <see cref="PinTeleportDistance"/> when the next step runs.
    /// </summary>
    void CarrySkippedPins()
    {
        foreach (var r in _stepBodies)
        {
            if (r.Frozen || (r.Mask & RagdollPart.CarryMode) == 0 || !r.Setup.Animal) continue;

            var targets = r.PinTarget;
            r.PinTarget = null;
            if (targets is null) continue;

            var delta = Vector3.Zero;
            bool hasDelta = false;
            for (int b = 0; b < r.Bodies.Length; b++)
            {
                if (r.Bodies[b] is not { } handle || r.Dynamic[b]) continue;

                var body = _physics.Simulation.Bodies.GetBodyReference(handle);
                var to = new RigidPose(targets[b].Position, targets[b].Rotation);
                if (!hasDelta)
                {
                    delta = to.Position - body.Pose.Position;
                    hasDelta = true;
                }

                body.Pose = to;
                body.Velocity = default;
                if (!body.Awake) body.Awake = true;
            }

            if (!hasDelta) continue;

            for (int b = 0; b < r.Bodies.Length; b++)
            {
                if (r.Bodies[b] is not { } handle || !r.Dynamic[b]) continue;

                var body = _physics.Simulation.Bodies.GetBodyReference(handle);
                body.Pose.Position += delta;
                if (!body.Awake) body.Awake = true;
            }
        }
    }

    /// <summary>
    /// A body that went through the ground between two ticks is put back on it. The ground is a one-sided mesh, so a body that tunnels
    /// (<see cref="RagdollPhysics.MaxSpeed"/> makes it rare, not impossible: a thin limb spun hard onto a slope) has nothing left to stop it and
    /// would fall on until the freeze. Only a crossing counts, from at or above the surface to more than <see cref="SinkDepth"/> under it: a body
    /// that starts below the terrain (a floor sunk into a hill) is left where it is.
    /// </summary>
    void Surface(Ragdoll r, IRagdollEnvironment env, bool indoors)
    {
        if (indoors) return;
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is not { } handle || !r.Dynamic[b]) continue;
            var body = _physics.Simulation.Bodies.GetBodyReference(handle);
            var now = body.Pose.Position;
            float ground = env.GroundHeight(now.X, now.Z, now.Y);
            if (now.Y >= ground - SinkDepth || env.IsInsideCutInterior(now)) continue;
            var before = r.Pose[b].Position;
            if (before.Y < env.GroundHeight(before.X, before.Z, before.Y) - SinkDepth) continue;
            body.Pose.Position = new Vector3(now.X, ground + SinkDepth, now.Z);
            body.Velocity.Linear = new Vector3(body.Velocity.Linear.X, MathF.Max(body.Velocity.Linear.Y, 0), body.Velocity.Linear.Z);
            if (!body.Awake) body.Awake = true;
        }
    }

    /// <summary>
    /// Reads the bodies' poses back into <see cref="Ragdoll.Pose"/>.
    /// </summary>
    void ReadBack(Ragdoll r)
    {
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is { } handle)
            {
                var pose = _physics.Simulation.Bodies.GetBodyReference(handle).Pose;
                r.Pose[b] = new RigidTransform(pose.Position, pose.Orientation);
            }
        }
    }

    /// <summary>
    /// Whether enough bodies are asleep. With <paramref name="owner"/>, count bodies still relative to that obstacle's
    /// body under them (a body lying on a moving deck moves with it).
    /// </summary>
    bool MeetsStillShare(Ragdoll r, int owner = 0)
    {
        int still = 0, count = 0;
        var spin = owner != 0 ? _obstacles!.SpinOf(owner) : Vector3.Zero;
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is not { } handle) continue;

            count++;
            var body = _physics.Simulation.Bodies.GetBodyReference(handle);

            // A falling body can be momentarily slow while still awake (#4271). Only a moving deck needs a relative speed test.
            if (owner == 0)
            {
                if (!body.Awake) still++;

                continue;
            }

            var linear = body.Velocity.Linear - _obstacles!.VelocityAt(owner, body.Pose.Position);
            var angular = body.Velocity.Angular - spin;
            if (linear.LengthSquared() < StillLinear && angular.LengthSquared() < StillAngular) still++;
        }

        // FUN_1407d2440 truncates the required count before comparing. The moving deck keeps its own fractional threshold.
        if (owner == 0) return still >= (int)(count * FreezeShare);

        return count == 0 || still / (float)count >= FreezeShare;
    }

    /// <summary>
    /// A ragdoll of a race that <c>swims</c> (race byte <c>+0x79</c>) whose root is at or under the water level (docs/game/ragdolls.md "Bodies:
    /// kinematic or simulated").
    /// </summary>
    static bool Afloat(World world, Ragdoll r) =>
        r.Pose.Length > 0 && r.Definition.RootAt(r.Pose).Y <= Data.World.WorldWater.Height
        && world.Characters.TryResolveNext(r.Id, out int slot) && world.Characters.Cold(slot) is { } cold && (cold.Race?.Swims == true || cold.Remote?.Swims == true);

    /// <summary>
    /// Buoyancy (<b>Observed</b>, the ragdoll update): while <see cref="Afloat"/>, each simulated body under the water level gets an upward
    /// acceleration of 98.1 + ln(level - y + 1), which beats gravity, so the body floats up to the surface.
    /// </summary>
    void Buoy(World world, Ragdoll r, float dt)
    {
        if (!Afloat(world, r)) return;
        float level = Data.World.WorldWater.Height;
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is not { } handle || !r.Dynamic[b]) continue;
            var body = _physics.Simulation.Bodies[handle];
            float y = body.Pose.Position.Y;
            if (y > level) continue;
            body.Velocity.Linear.Y += dt * (RagdollPhysics.Gravity + StrictMathF.Log(level - y + 1));
            body.Awake = true;
        }
    }

    /// <summary>
    /// A downed character without a ragdoll (no ragdoll file for its look): takes a pending <see cref="CharacterCold.Launch"/> as a slide, and moves
    /// along it, dragging to a stop, kept on the ground. Not in a bed, a cage or carried.
    /// </summary>
    static void Slide(ref CharacterHot hot, CharacterCold cold, IRagdollEnvironment env, float dt)
    {
        if (cold.Launch is { } launch)
        {
            cold.Launch = null;
            if (cold.InSomething == Locks.HeldState.None && cold.CarriedBy.IsNone && cold.Medical is { Incapacitated: true })
                cold.Slide = new Vector3(launch.X, 0, launch.Z);
        }

        var v = cold.Slide;
        if (v == default) return;
        var at = hot.Position + v * dt;
        hot.Position = new Vector3(at.X, env.GroundHeight(at.X, at.Z, hot.Position.Y), at.Z);
        hot.Velocity = Vector3.Zero;
        v *= StrictMathF.Exp(-SlideDrag * dt);
        cold.Slide = v.Length() < SlideStop ? default : v;
    }

    /// <summary>
    /// Throws a whole-body ragdoll: adds <paramref name="push"/> to every simulated body (arms and legs spun by it, <see cref="StartVelocity"/>). A
    /// frozen ragdoll is rebuilt from its pose first, so it is simulated again with its joints; the ragdoll's age starts over.
    /// </summary>
    void Launch(World world, Ragdoll r, Vector3 push, bool soft, ulong seed)
    {
        if (r.Frozen) Rebuild(r, r.Mask, (RigidTransform[])r.Pose.Clone(), default, soft, seed, IsIndoors(world, r.Definition.RootAt(r.Pose)));
        var blow = new RagdollBlow(push, push, null);
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is not { } handle || !r.Dynamic[b]) continue;
            var body = _physics.Simulation.Bodies.GetBodyReference(handle);
            var add = StartVelocity(r, b, blow, (-1, 0), seed);
            body.Velocity.Linear += add.Linear;
            body.Velocity.Angular += add.Angular;
            body.Awake = true;
        }

        (r.Age, r.WindowStart) = (0, FreezeEarliest);
    }

    /// <summary>
    /// Whether a whole ragdoll at <paramref name="root"/> freezes this step (<c>FUN_1407d2440</c>, <b>Verified</b> by decompile): not before
    /// <see cref="FreezeEarliest"/>; within <see cref="FreezeWindow"/> after its window began once <see cref="FreezeShare"/> of its bodies are still;
    /// past it when the ray from <see cref="FreezeRayRise"/> above the root down meets the terrain or a building within
    /// <see cref="FreezeGroundReach"/>, else the window starts again (a body falling from a cliff falls on). Buildings on the way still being read
    /// ask again shortly, as the original's pending ray does. Meitou: one that touched a moving obstacle in the last step settles by the obstacle's rule
    /// (<see cref="SettlesOnObstacle"/>) and freezes onto it (the original has no moving ground: frozen in place, it hung where the obstacle was).
    /// </summary>
    bool Settles(Ragdoll r, IRagdollEnvironment env, Vector3 root, bool indoors = false)
    {
        if (r.Age < FreezeEarliest) return false;
        if (r.Support != 0) return SettlesOnObstacle(r);
        if (_options is { AdvancedRagdolls: true } && r.Age < MidAirLimit && !Rests(env, r.Pose, r.Definition, buildings: true, indoors))
        {
            r.WindowStart = r.Age;
            return false;
        }

        if (r.Age - r.WindowStart <= FreezeWindow) return MeetsStillShare(r);

        var top = root + new Vector3(0, FreezeRayRise, 0);
        float building = Combat.SolidHits.BuildingHit(env, top, new Vector3(0, -FreezeGroundReach, 0), out bool ready, includeFeatures: !indoors);
        if (!ready)
        {
            r.WindowStart = r.Age - FreezePending;
            return false;
        }

        if (building >= 0 || !indoors && top.Y - env.GroundHeight(root.X, root.Z, root.Y) <= FreezeGroundReach) return true;

        r.WindowStart = r.Age;
        return false;
    }

    /// <summary>
    /// Whether a pose rests on something (upstream #1574): a body's centre within its reach and <see cref="RestGap"/> above the terrain under it or,
    /// with <paramref name="buildings"/>, above a building's collision (collision still being read counts as resting). Indoor ragdolls (group 4)
    /// rest only on building collision, skipping terrain and exterior map features. Without the <paramref name="definition"/> each body reaches
    /// <see cref="UnknownReach"/>.
    /// </summary>
    internal static bool Rests(
        IRagdollEnvironment env, ReadOnlySpan<RigidTransform> pose, RagdollDefinition? definition, bool buildings, bool indoors = false)
    {
        for (int b = 0; b < pose.Length; b++)
        {
            var at = pose[b].Position;
            float gap = (definition is null ? UnknownReach : Reach(definition.Bodies[b])) + RestGap;
            if (!indoors && at.Y - env.GroundHeight(at.X, at.Z, at.Y) <= gap) return true;
            if (!buildings) continue;

            var down = new Vector3(0, -gap, 0);
            float hit = Combat.SolidHits.BuildingHit(env, at, down, out bool ready, includeFeatures: !indoors);
            if (!ready || hit >= 0) return true;
        }

        return false;
    }

    /// <summary>
    /// How far a body's shape reaches from its centre at most: a sphere's radius, a capsule's radius and half length, half a box's diagonal, a hull's
    /// farthest point.
    /// </summary>
    internal static float Reach(RagdollBody body) => body.Type switch
    {
        PhysicsShapeType.Sphere => body.Size.X,
        PhysicsShapeType.Capsule => body.Size.X + body.Size.Y / 2,
        PhysicsShapeType.Mesh when body.Hull is { Length: > 0 } hull => hull.Max(p => p.Length()),
        _ => body.Size.Length() / 2,
    };

    /// <summary>
    /// How thick a body's shape is round its centre: a sphere's or a capsule's radius, half a box's least side, the reach of others; what a strike
    /// tests (<see cref="RagdollStrike.Hit"/>), so a long bone above a low box is not taken for met by it.
    /// </summary>
    static float Thickness(RagdollBody body) => body.Type switch
    {
        PhysicsShapeType.Sphere or PhysicsShapeType.Capsule => body.Size.X,
        PhysicsShapeType.Box => MathF.Min(body.Size.X, MathF.Min(body.Size.Y, body.Size.Z)) / 2,
        _ => Reach(body),
    };

    /// <summary>
    /// Freezes a settled ragdoll: the joints go and the bodies stay as still kinematic ones, which others still land on.
    /// </summary>
    void Freeze(Ragdoll r)
    {
        ReadBack(r);

        foreach (var joint in r.Joints) _physics.Simulation.Solver.Remove(joint);
        r.Joints.Clear();
        SetTone(r, Tone.None);
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is { } handle)
            {
                var body = _physics.Simulation.Bodies.GetBodyReference(handle);
                body.Velocity = default;
                if (r.Dynamic[b]) body.BecomeKinematic();
            }
        }

        (r.Frozen, r.FoundFinite) = (true, false);
        r.PinTarget = null;
        if (r.Support != 0 && (r.Mask & RagdollPart.Whole) != 0 && _obstacles?.PoseOf(r.Support) is { } carrier) Mount(r, carrier);
    }

    #region Bodies on moving obstacles

    /// <summary>
    /// The jolt (g) under which a moving obstacle is calm for the bodies on it (with a tilt under <see cref="SlideDegrees"/>), and below the seconds it
    /// must stay calm before one freezes onto it (Meitou, docs/modding.md "Carriers").
    /// </summary>
    const float CalmJolt = 1;
    /// <summary>
    /// The seconds an obstacle must stay calm before a body freezes onto it.
    /// </summary>
    internal const float CalmSeconds = 1.5f;
    /// <summary>
    /// The jolt (g) and the tilt (degrees) past which a body frozen onto an obstacle wakes: a bump, a crash, a slope it would slide down.
    /// </summary>
    internal const float WakeJolt = 1.5f, SlideDegrees = 20;
    /// <summary>
    /// The ticks a ragdoll passes through the obstacle that struck its character (0.4 s; engine choice): the thrown body clears it.
    /// </summary>
    const int PassTicks = 12;

    /// <summary>
    /// After the step: what <paramref name="r"/>'s bodies touched (<see cref="Ragdoll.Support"/>, <see cref="Ragdoll.Grounded"/>).
    /// </summary>
    void ReadTouches(Ragdoll r)
    {
        (r.Support, r.Grounded) = (0, false);
        foreach (var handle in r.Bodies)
        {
            if (handle is not { } h) continue;

            ref var tag = ref _physics.Tag(h);
            if (tag.TouchedObstacle != 0) r.Support = tag.TouchedObstacle;
            r.Grounded |= tag.TouchedGround;
        }
    }

    /// <summary>
    /// Whether a body at <paramref name="at"/> is indoors (original Kenshi PhysX collision group 4: collides with buildings and characters, not
    /// terrain or exterior map features): in a room of an intact building with a real interior (<c>FUN_1405c8740</c>, <b>Verified</b>). In one
    /// with a blank interior it meets the terrain, which is the floor of some (the Ash Dome Ruin).
    /// </summary>
    internal static bool IsIndoors(World world, Vector3 at) => world.Sight.InsideRealInterior(at);

    /// <summary>
    /// Before a step: the touches of the simulated ragdolls' bodies cleared, their indoor collision flag (<see cref="BodyTag.Indoors"/>) refreshed,
    /// and the obstacle each passes through (<see cref="BodyTag.Passes"/>) until <see cref="Ragdoll.PassUntil"/>.
    /// </summary>
    void ClearTouches(World world)
    {
        long tick = world.Tick;
        foreach (var r in _stepBodies)
        {
            if (r.Frozen) continue;

            int passes = tick <= r.PassUntil ? r.PassObstacle : 0;
            bool indoors = (r.Mask & RagdollPart.CarryMode) == 0 && IsIndoors(world, r.Definition.RootAt(r.Pose));
            foreach (var handle in r.Bodies)
            {
                if (handle is not { } h) continue;

                ref var tag = ref _physics.Tag(h);
                (tag.TouchedObstacle, tag.TouchedGround, tag.Passes, tag.Indoors) = (0, false, passes, indoors);
            }
        }
    }

    /// <summary>
    /// Whether a ragdoll lying on a moving obstacle settles: the obstacle calm (<see cref="Calm"/>) for <see cref="CalmSeconds"/>, and not moving when the
    /// body also touches the ground, then <see cref="FreezeShare"/> of its bodies still against the deck under them; else its window starts again.
    /// It freezes onto the obstacle (<see cref="Mount"/>).
    /// </summary>
    bool SettlesOnObstacle(Ragdoll r)
    {
        if (_obstacles?.UnrestOf(r.Support) is not { } unrest || !Calm(unrest) || r.Grounded && unrest.Moving)
        {
            r.WindowStart = r.Age;
            return false;
        }

        return r.Age - r.WindowStart >= CalmSeconds && MeetsStillShare(r, r.Support);
    }

    /// <summary>
    /// Whether a moving obstacle is calm for those lying on it: under <see cref="CalmJolt"/>, tilted under <see cref="SlideDegrees"/>, no part
    /// of it shifting.
    /// </summary>
    internal static bool Calm(MovingObstacles.Unrest unrest) =>
        unrest.Jolt < CalmJolt && unrest.UpY >= StrictMathF.Cos(SlideDegrees * MathF.PI / 180) && !unrest.Shifting;

    /// <summary>
    /// Freezes <paramref name="r"/> onto the obstacle it lies on, now at <paramref name="carrier"/>: each body's pose kept in the obstacle's space.
    /// </summary>
    void Mount(Ragdoll r, BepuPhysics.RigidPose carrier)
    {
        var back = Quaternion.Conjugate(carrier.Orientation);
        r.Local = new RigidTransform[r.Pose.Length];
        for (int b = 0; b < r.Pose.Length; b++)
        {
            var p = r.Pose[b];
            r.Local[b] = new RigidTransform(Vector3.Transform(p.Position - carrier.Position, back), Quaternion.Normalize(back * p.Rotation));
        }

        (r.Carrier, r.Mixed) = (r.Support, r.Grounded);
    }

    /// <summary>
    /// A frozen whole-body ragdoll and the moving obstacles (Meitou: the original has no moving ground): one frozen onto one rides it
    /// (<see cref="Ride"/>); one frozen elsewhere wakes when a moving or shifting obstacle presses into it.
    /// </summary>
    void FrozenByObstacles(World world, Ragdoll r, ref CharacterHot hot)
    {
        if (r is not { Frozen: true, Unloaded: false } || (r.Mask & RagdollPart.Whole) == 0 || _obstacles is null) return;

        if (r.Carrier != 0)
        {
            Ride(world, r, ref hot);
            return;
        }

        if (_obstacles.Count > 0 && _obstacles.Touches(r.Definition.RootAt(r.Pose), movingOnly: true)) Wake(world, r, Vector3.Zero);
    }

    /// <summary>
    /// A ragdoll frozen onto an obstacle put where the obstacle has it now; woken (with the obstacle's motion there) when the obstacle is gone, jolts
    /// past <see cref="WakeJolt"/>, tilts past <see cref="SlideDegrees"/>, moves its ramp under it, or moves off while the body also lies on the
    /// ground.
    /// </summary>
    void Ride(World world, Ragdoll r, ref CharacterHot hot)
    {
        var obstacles = _obstacles!;
        var root = r.Definition.RootAt(r.Pose);
        if (obstacles.PoseOf(r.Carrier) is not { } pose || obstacles.UnrestOf(r.Carrier) is not { } unrest || Shaken(r, unrest, root))
        {
            Wake(world, r, obstacles.VelocityAt(r.Carrier, root));
            return;
        }

        var frame = new RigidTransform(pose.Position, pose.Orientation);
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            r.Pose[b] = r.Local[b].Then(frame);
            if (r.Bodies[b] is not { } handle) continue;

            var body = _physics.Simulation.Bodies.GetBodyReference(handle);
            body.Pose = new BepuPhysics.RigidPose(r.Pose[b].Position, r.Pose[b].Rotation);
        }

        hot.Position = r.Definition.RootAt(r.Pose);
        hot.Velocity = Vector3.Zero;
    }

    /// <summary>
    /// Whether the obstacle shakes a body frozen on it loose: a jolt past <see cref="WakeJolt"/>, a tilt past <see cref="SlideDegrees"/>, its ramp
    /// moving under the body, or moving off while the body also lies on the ground.
    /// </summary>
    bool Shaken(Ragdoll r, MovingObstacles.Unrest unrest, Vector3 root)
    {
        if (unrest.Jolt > WakeJolt || unrest.UpY < StrictMathF.Cos(SlideDegrees * MathF.PI / 180)) return true;
        if (r.Mixed && unrest.Moving) return true;

        return unrest.Shifting && _obstacles!.Touches(-r.Carrier, root);
    }

    /// <summary>
    /// Wakes a frozen ragdoll where it lies (built again, to fall, slide or ride on), its bodies moving at <paramref name="velocity"/>.
    /// </summary>
    void Wake(World world, Ragdoll r, Vector3 velocity)
    {
        bool indoors = IsIndoors(world, r.Definition.RootAt(r.Pose));
        Rebuild(r, r.Mask, (RigidTransform[])r.Pose.Clone(), default, _options is { AdvancedRagdolls: true }, world.Seed, indoors);
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is not { } handle || !r.Dynamic[b]) continue;

            _physics.Simulation.Bodies.GetBodyReference(handle).Velocity.Linear = velocity;
        }
    }

    #endregion

    /// <summary>
    /// Moves every body by <paramref name="by"/> and stops it.
    /// </summary>
    void Shift(Ragdoll r, Vector3 by)
    {
        for (int b = 0; b < r.Bodies.Length; b++)
        {
            if (r.Bodies[b] is { } handle)
            {
                var body = _physics.Simulation.Bodies.GetBodyReference(handle);
                body.Pose.Position += by;
                body.Velocity = default;
            }
        }

        r.FoundFinite = false;
        ReadBack(r);
    }

    /// <summary>
    /// Starts getting up: the character turns to face from the root to the head along the ground and stands on the ground under the root (where
    /// the root is, over a carrier's floor off the walkable surface); the bones blend back.
    /// </summary>
    void StartGetUp(World world, Ragdoll r, ref CharacterHot hot)
    {
        var rig = r.Setup.Rig;
        var root = r.Definition.RootAt(r.Pose);
        if (rig.Handle("Bip01 Head") is int head && r.Definition.BodyOfBone[head] is int hb and >= 0)
        {
            var toward = r.Pose[hb].Position - root;
            if (toward.X * toward.X + toward.Z * toward.Z > 1e-4f) hot.Yaw = StrictMathF.Atan2(toward.X, toward.Z);
        }

        StandUp(world, root, ref hot);
        r.BlendLeft = GetUpBlend;
    }

    /// <summary>
    /// Puts a character getting up on the ground under its ragdoll's <paramref name="root"/>. Meitou: also a root still in the air (a stun knock-out
    /// worn off within ticks, the body still falling, #2118) or against a moving obstacle stands on the ground under it, not where the root hangs;
    /// only over a carrier's floor (which takes it aboard) it stays.
    /// </summary>
    internal static void StandUp(World world, Vector3 root, ref CharacterHot hot)
    {
        var walk = world.Walkability;
        if (walk.IsWalkable(root.X, root.Z, root.Y) || !world.CarrierSpaces.Over(root))
            hot.Position = new Vector3(root.X, walk.GroundHeight(root.X, root.Z, root.Y), root.Z);
    }

    /// <summary>
    /// The bones the ragdoll sets, in the model space of <paramref name="placement"/>: the simulated bodies' bones (all of them while getting up,
    /// blended).
    /// </summary>
    static BonePose? Build(Ragdoll r, Matrix4x4 placement)
    {
        bool blending = r.Mask == RagdollPart.None;
        if (!blending && !r.Dynamic.Any(d => d)) return null;
        if (!Matrix4x4.Invert(placement, out var toModel)) return null;
        var turn = TurnOf(placement);
        var unturn = Quaternion.Inverse(turn);
        var pose = new BonePose(r.Setup.Rig.BoneCount) { Weight = blending ? r.BlendLeft / GetUpBlend : 1 };
        var bodies = r.Definition.Bodies;
        for (int b = 0; b < bodies.Length; b++)
        {
            if (!blending && (b >= r.Dynamic.Length || !r.Dynamic[b] || r.Bodies[b] is null)) continue;
            var bone = bodies[b].BoneInBody.Then(r.Pose[b]);
            int h = bodies[b].Bone;
            pose.Set[h] = true;
            pose.Rotation[h] = Quaternion.Normalize(unturn * bone.Rotation);
            pose.Position[h] = Vector3.Transform(bone.Position, toModel);
        }

        PlaceRootWithoutBody(r.Setup.Rig, r.Definition, pose);
        return pose;
    }

    /// <summary>
    /// A ragdoll file with no actor on <c>Bip01</c> (the Cannibals') leaves the skeleton root at the node with its animated offsets, so the
    /// drawn body hangs above its bodies on the ground (docs/game/ragdolls.md "Per frame"). Sets the root from the simulated trunk bone nearest
    /// it, through their offset in the binding pose. A root with a body (simulated or pinned, such as a carried animal's <c>Bip01</c>) keeps it,
    /// and so does a ragdoll with no trunk body (carried human, a limb).
    /// </summary>
    static void PlaceRootWithoutBody(SkeletonRig rig, RagdollDefinition definition, BonePose pose)
    {
        if (rig.Handle("Bip01") is not int root || pose.Set[root] || definition.BodyOfBone[root] >= 0) return;
        if (NearestTrunkBone(rig, pose, root) is not int anchor) return;

        var rootBind = Quaternion.Inverse(rig.BindRotationInverse[root]);
        var anchorBind = Quaternion.Inverse(rig.BindRotationInverse[anchor]);
        var relative = Quaternion.Normalize(Quaternion.Inverse(rootBind) * anchorBind);
        var offset = Vector3.Transform(rig.BindPosition[anchor] - rig.BindPosition[root], Quaternion.Inverse(rootBind));
        var rotation = Quaternion.Normalize(pose.Rotation[anchor] * Quaternion.Inverse(relative));
        var position = pose.Position[anchor] - Vector3.Transform(offset, rotation);

        if (!float.IsFinite(position.X + position.Y + position.Z) || !float.IsFinite(rotation.W)) return;

        pose.Set[root] = true;
        pose.Rotation[root] = rotation;
        pose.Position[root] = position;
    }

    /// <summary>
    /// The set spine or pelvis bone with the fewest links to <paramref name="root"/>; null when none descends from it (a carried or limb ragdoll
    /// simulates no trunk bone, and its root stays animated).
    /// </summary>
    static int? NearestTrunkBone(SkeletonRig rig, BonePose pose, int root)
    {
        int? anchor = null;
        int best = int.MaxValue;
        for (int h = 0; h < pose.Set.Length; h++)
        {
            if (!pose.Set[h] || !IsTrunk(rig.ByHandle[h]?.Name)) continue;
            if (LinksTo(rig, h, root) is not int depth || depth >= best) continue;

            best = depth;
            anchor = h;
        }

        return anchor;
    }

    /// <summary>
    /// Whether a bone name is a spine or pelvis bone.
    /// </summary>
    static bool IsTrunk(string? name) =>
        name is not null && (name.Contains("Spine", StringComparison.Ordinal) || name.Contains("Pelvis", StringComparison.Ordinal));

    /// <summary>
    /// How many parent links lead from <paramref name="bone"/> up to <paramref name="root"/>; null when it is not under it.
    /// </summary>
    static int? LinksTo(SkeletonRig rig, int bone, int root)
    {
        int depth = 0;
        for (int at = bone; at >= 0 && depth <= rig.BoneCount; at = rig.Parent[at], depth++)
        {
            if (at == root) return depth;
        }

        return null;
    }

    #endregion

    #region A replica's shadow of a character

    /// <summary>
    /// How far (units, 1 m) a whole body's root may be from the server's position before it is pulled back (docs/replication.md "Ragdolls on a
    /// replica"; engine choice).
    /// </summary>
    public const float TetherSlack = 10;
    /// <summary>
    /// The share of what the root is past the slack that a tick pulls it back by, and the most it moves in one tick (units).
    /// </summary>
    const float TetherPull = 0.25f, TetherMaxStep = 8;

    /// <summary>
    /// The placement a shadow's bones are published in: where the replica draws the model (<see cref="RagdollRemote.Position"/>), not where the
    /// local ragdoll's root lies, so the offset of a body from the server's place shows in the pose.
    /// </summary>
    static Matrix4x4 RemotePlacement(Ragdoll r, CharacterCold cold, RagdollRemote remote) =>
        Placement(r, cold.CarriedBy.IsNone, cold.CarryAttach, new CharacterHot { Position = remote.Position, Yaw = remote.Yaw });

    /// <summary>
    /// The ticks (1 s) a body may be cut off from the server's place before it is put back there, and how often that is tried for one knockdown
    /// (engine choices: a body thrown over an edge gets the time to land where the server's does, and one that falls off again is not moved for
    /// ever).
    /// </summary>
    const int PutBackTicks = 30, MaxPutBacks = 3;
    /// <summary>
    /// How much lower (units) than the server's place a root within the slack must lie before a floor between the two is looked for (engine choice:
    /// more than the parts of a body lying on one floor differ in height).
    /// </summary>
    const float UnderFloor = 3;

    /// <summary>
    /// The animated pose moved so that its root body is at <paramref name="root"/>, then up until no body is under the floor the root rests on: the
    /// animation is a standing one as a rule, whose legs reach through that floor, and a floor holds from both sides.
    /// </summary>
    static RigidTransform[] AtRoot(Ragdoll r, RigidTransform[] animated, Vector3 root, IRagdollEnvironment env)
    {
        var by = root - r.Definition.RootAt(animated);
        float reach = Reach(r.Definition.Bodies[r.Definition.Root]) + RestGap;
        float floor = Combat.SolidHits.BuildingHit(env, root, new Vector3(0, -reach, 0), out _);
        if (floor >= 0)
        {
            float lowest = float.MaxValue;
            for (int b = 0; b < animated.Length; b++) lowest = MathF.Min(lowest, animated[b].Position.Y - Thickness(r.Definition.Bodies[b]));

            by.Y = MathF.Max(by.Y, root.Y - floor * reach - lowest);
        }

        r.Lift = r.Definition.RootAt(animated).Y + by.Y - root.Y;

        return [.. animated.Select(p => p with { Position = p.Position + by })];
    }

    /// <summary>
    /// Pulls a whole body's root towards the server's position (<see cref="RagdollRemote.Position"/>) once it is more than <see cref="TetherSlack"/>
    /// from it: every body moves by <see cref="TetherPull"/> of the excess a tick, speeds kept, so the body slides to it while it falls or lies. The
    /// height it was started above the place (<see cref="Ragdoll.Lift"/>) it comes down by itself: pulled, a long-legged animal went through the floor
    /// it was lifted over. A carried body or limbs are the carrier's and the animation's, and never tethered. Counts the ticks the pull is in vain
    /// (<see cref="Ragdoll.CutOffTicks"/>).
    /// </summary>
    void Tether(Ragdoll r, RagdollRemote remote, CharacterCold cold, IRagdollEnvironment env)
    {
        if ((r.Mask & RagdollPart.Whole) == 0 || (r.Mask & RagdollPart.CarryMode) != 0 || !cold.CarriedBy.IsNone || r.Bodies.Length == 0) return;

        var root = r.Definition.RootAt(r.Pose);
        var error = remote.Position - root;
        float distance = error.Length();
        if (!float.IsFinite(distance)) return;

        r.CutOffTicks = r.PutBacks < MaxPutBacks && CutOff(r, root, error, distance, env) ? r.CutOffTicks + 1 : 0;
        r.Lift = Math.Clamp(-error.Y, 0, r.Lift);
        error.Y += r.Lift;
        distance = error.Length();
        if (distance <= TetherSlack) return;

        var by = error / distance * MathF.Min((distance - TetherSlack) * TetherPull, TetherMaxStep);
        foreach (var handle in r.Bodies)
        {
            if (handle is { } body) _physics.Simulation.Bodies.GetBodyReference(body).Pose.Position += by;
        }

        if (r.Anchor is { } anchor) _physics.Simulation.Bodies.GetBodyReference(anchor).Pose.Position += by;
        r.Insert = r.Insert with { Position = r.Insert.Position + by };
        r.FoundFinite = false;
        ReadBack(r);
    }

    /// <summary>
    /// Whether a floor or a wall keeps the body at <paramref name="root"/> from the server's place, <paramref name="error"/> away: past the slack
    /// anything solid between the two, within it only a floor over the body that the server's lies on. The tether then presses the body against it
    /// for ever (#3604: a boss lying on an upper floor hung under it on a client).
    /// </summary>
    static bool CutOff(Ragdoll r, Vector3 root, Vector3 error, float distance, IRagdollEnvironment env)
    {
        if (distance > TetherSlack) return Combat.SolidHits.BuildingHit(env, root, error, out _) >= 0;

        // A settled body was looked at while it moved.
        if (error.Y < UnderFloor || r.Frozen && r.CutOffTicks == 0) return false;

        return Combat.SolidHits.BuildingHit(env, root, new Vector3(0, error.Y, 0), out _) >= 0;
    }

    /// <summary>
    /// Takes the bodies out of the scene, to be started again at the server's place (<see cref="AtRoot"/>) as a character's first seen down are.
    /// </summary>
    void PutBack(Ragdoll r)
    {
        TakeOut(r);
        (r.CutOffTicks, r.PutBacks) = (0, r.PutBacks + 1);
    }

    #endregion

    #region Removal and the hash

    /// <summary>
    /// Takes the ragdoll out of the scene with nothing simulated, so the next tick that wants one builds it anew.
    /// </summary>
    void TakeOut(Ragdoll r)
    {
        Clear(r);
        (r.Mask, r.Frozen, r.Unloaded, r.Carrier) = (RagdollPart.None, false, false, 0);
    }

    /// <summary>
    /// Removes the ragdoll's joints, servos and bodies from the scene.
    /// </summary>
    void Clear(Ragdoll r)
    {
        foreach (var joint in r.Joints) _physics.Simulation.Solver.Remove(joint);
        r.Joints.Clear();
        SetTone(r, Tone.None);
        for (int b = 0; b < r.Bodies.Length; b++)
            if (r.Bodies[b] is { } handle) _physics.Simulation.Bodies.Remove(handle);
        if (r.Anchor is { } anchor) _physics.Simulation.Bodies.Remove(anchor);
        r.Anchor = null;
        r.PinTarget = null;
        r.Bodies = [];
        r.Dynamic = [];
    }

    /// <summary>
    /// Removes any active ragdoll or server root proxy for <paramref name="id"/> so a relocated character settles afresh at its new spot (serial
    /// phases only).
    /// </summary>
    internal void Drop(CharacterId id)
    {
        if (_ragdolls.TryGetValue(id, out var r))
        {
            Destroy(r);
            _order.Remove(id);
        }

        _proxies?.Remove(id);
    }

    /// <summary>
    /// Removes the ragdoll from the scene and the system.
    /// </summary>
    void Destroy(Ragdoll r)
    {
        Clear(r);
        _ragdolls.Remove(r.Id);
    }

    /// <summary>
    /// Adds the ragdolls to the world's state hash, in the order they were made.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        _proxies?.Hash(ref hasher);
        if (_ragdolls.Count == 0) return;
        hasher.Add(0x52616764);
        foreach (var id in _order)
        {
            var r = _ragdolls[id];
            hasher.Add(id);
            hasher.Add((int)r.Mask);
            hasher.Add(r.Frozen);
            if (r.Unloaded) hasher.Add(true);
            hasher.Add(r.Age);
            if (r.WindowStart != FreezeEarliest) hasher.Add(r.WindowStart);
            hasher.Add(r.BlendLeft);
            if (r.Anchor is not null) hasher.Add(r.Insert.Position);
            foreach (var p in r.Pose)
            {
                hasher.Add(p.Position);
                hasher.Add(p.Rotation.X);
                hasher.Add(p.Rotation.Y);
                hasher.Add(p.Rotation.Z);
                hasher.Add(p.Rotation.W);
            }
        }
    }

    /// <summary>
    /// Frees the physics scene and its threads.
    /// </summary>
    public void Dispose()
    {
        _physics.Dispose();
        _threads.Dispose();
    }

    #endregion
}
