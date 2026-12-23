using System.Numerics;
using System.Runtime.CompilerServices;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;
using Meitou.Data.World;
using Meitou.Simulation.Physics;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// What a body is to the collision filter: its ragdoll (a running number, 0 for none) and its index there, and the bodies of the same ragdoll joined
/// to it.
/// </summary>
internal struct BodyTag
{
    /// <summary>
    /// The body's ragdoll (0: none).
    /// </summary>
    public int Ragdoll;
    /// <summary>
    /// The body's index in its ragdoll.
    /// </summary>
    public int Index;
    /// <summary>
    /// The bodies of the same ragdoll joined to it, one bit per index (indices from 64 on are not filtered).
    /// </summary>
    public ulong Joined;
    /// <summary>
    /// The moving obstacle a ragdoll body passes through for now (its owner; 0: none): the one that just struck its character, which its new bodies
    /// start inside (pushed out, they lost their throw out of the top, onto the floor). Only that ragdoll passes: the obstacle as a whole switched
    /// off let the bodies lying on its deck fall through it whenever it struck someone.
    /// </summary>
    public int Passes;
    /// <summary>
    /// A moving obstacle's owner (its number, <see cref="MovingObstacles"/>; 0: not an obstacle).
    /// </summary>
    public int Obstacle;
    /// <summary>
    /// A ragdoll body's touches in the last step: the moving obstacle it touched (its owner; 0: none) and whether it touched the ground or a building
    /// (a static). Set by the contact rules (any worker; each sets the same values), cleared before each step (<see cref="RagdollSystem"/>).
    /// </summary>
    public int TouchedObstacle;
    /// <summary>
    /// Whether the body touched a static in the last step.
    /// </summary>
    public bool TouchedGround;
    /// <summary>
    /// Whether this ragdoll body is inside a building (the original's collision group 4, docs/game/ragdolls.md "Collision groups"): collides with
    /// buildings, not with the terrain (group 2) or map features (group 14).
    /// </summary>
    public bool Indoors;
}

/// <summary>
/// The contact rules (docs/game/ragdolls.md, "Collision groups" and the materials): ragdolls collide with each other, with the ground and the
/// buildings, but two bodies of one ragdoll joined by a joint do not (no shipped joint turns that on). Friction 4: the game's ragdoll material has
/// dynamic friction 1 under an SDK dynamic friction scaling of 4 (its static 20 x 4 has no Bepu match; restitution 0.05 is left out, Bepu has
/// none).
/// </summary>
internal struct ContactRules : INarrowPhaseCallbacks
{
    /// <summary>
    /// The bodies' tags.
    /// </summary>
    public CollidableProperty<BodyTag> Tags;
    /// <summary>
    /// The static handles of building meshes (not ground or map-feature meshes), shared read-only during <see cref="RagdollPhysics.Step"/>.
    /// </summary>
    public HashSet<int>? BuildingStatics;

    /// <summary>
    /// Initializes the tags for the simulation.
    /// </summary>
    public void Initialize(BepuPhysics.Simulation simulation) => Tags.Initialize(simulation);

    /// <summary>
    /// Whether two collidables may touch: one must be dynamic; a static always may except that an indoor ragdoll (group 4) skips ground (group 2)
    /// and map-feature (group 14) statics; a ragdoll body and the obstacle it passes through (<see cref="BodyTag.Passes"/>) never; two bodies of one
    /// ragdoll only when no joint joins them.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin)
    {
        if (a.Mobility != CollidableMobility.Dynamic && b.Mobility != CollidableMobility.Dynamic) return false;
        if (a.Mobility == CollidableMobility.Static || b.Mobility == CollidableMobility.Static)
        {
            var (body, stat) = a.Mobility == CollidableMobility.Dynamic ? (a, b) : (b, a);
            return !Tags[body.BodyHandle].Indoors || BuildingStatics is null || BuildingStatics.Contains(stat.StaticHandle.Value);
        }
        ref var ta = ref Tags[a.BodyHandle];
        ref var tb = ref Tags[b.BodyHandle];
        if (ta.Obstacle != 0 && tb.Passes == ta.Obstacle || tb.Obstacle != 0 && ta.Passes == tb.Obstacle) return false;
        return ta.Ragdoll != tb.Ragdoll || ta.Ragdoll == 0 || tb.Index >= 64 || (ta.Joined & (1UL << tb.Index)) == 0;
    }

    /// <summary>
    /// Every child pair of a compound may touch.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

    /// <summary>
    /// Every contact gets <see cref="RagdollPhysics.Friction"/>, <see cref="RagdollPhysics.RecoverySpeed"/> and a stiff spring; a ragdoll body
    /// touching (a contact within <see cref="TouchGap"/>) a static or a moving obstacle notes it (<see cref="BodyTag.TouchedGround"/>,
    /// <see cref="BodyTag.TouchedObstacle"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold,
        out PairMaterialProperties pairMaterial)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        pairMaterial = new PairMaterialProperties(RagdollPhysics.Friction, RagdollPhysics.RecoverySpeed, new SpringSettings(30, 1));
        if (Touching(ref manifold))
        {
            Note(pair.A, pair.B);
            Note(pair.B, pair.A);
        }

        return true;
    }

    /// <summary>
    /// How far apart (units) a speculative contact still counts as touching.
    /// </summary>
    const float TouchGap = 0.5f;

    /// <summary>
    /// Whether a manifold has a contact within <see cref="TouchGap"/>.
    /// </summary>
    static bool Touching<TManifold>(ref TManifold manifold) where TManifold : unmanaged, IContactManifold<TManifold>
    {
        for (int i = 0; i < manifold.Count; i++)
        {
            manifold.GetContact(i, out _, out _, out float depth, out _);
            if (depth > -TouchGap) return true;
        }

        return false;
    }

    /// <summary>
    /// Notes on a ragdoll body (<paramref name="body"/>) what it touched: the ground or a building (a static), or a moving obstacle (its owner).
    /// </summary>
    readonly void Note(CollidableReference body, CollidableReference other)
    {
        if (body.Mobility != CollidableMobility.Dynamic) return;

        ref var tag = ref Tags[body.BodyHandle];
        if (tag.Ragdoll == 0) return;
        if (other.Mobility == CollidableMobility.Static) tag.TouchedGround = true;
        else if (Tags[other.BodyHandle].Obstacle is not 0 and var owner) tag.TouchedObstacle = owner;
    }

    /// <summary>
    /// Every child contact is kept.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB,
        ref ConvexContactManifold manifold) => true;

    /// <summary>
    /// Frees the tags.
    /// </summary>
    public void Dispose() => Tags.Dispose();
}

/// <summary>
/// Gravity and the damping of a simulated ragdoll body (docs/game/ragdolls.md: linear 0.05, angular 0.01 per second, gravity 98.1 units/s² down).
/// </summary>
internal struct Integration : IPoseIntegratorCallbacks
{
    /// <summary>
    /// The gravity of one step.
    /// </summary>
    Vector3Wide _gravityDt;
    /// <summary>
    /// The linear and angular damping factors of one step, and the squared speed and spin caps.
    /// </summary>
    Vector<float> _linear, _angular, _maxSpeedSquared, _maxSpinSquared;

    /// <summary>
    /// Angular motion is integrated without conserving momentum.
    /// </summary>
    public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
    /// <summary>
    /// Unconstrained bodies take no substeps.
    /// </summary>
    public readonly bool AllowSubstepsForUnconstrainedBodies => false;
    /// <summary>
    /// Kinematic bodies are not integrated.
    /// </summary>
    public readonly bool IntegrateVelocityForKinematics => false;

    /// <summary>
    /// Nothing to set up.
    /// </summary>
    public void Initialize(BepuPhysics.Simulation simulation) { }

    /// <summary>
    /// Works out the step's gravity, damping factors and caps.
    /// </summary>
    public void PrepareForIntegration(float dt)
    {
        _gravityDt = Vector3Wide.Broadcast(new Vector3(0, -RagdollPhysics.Gravity * dt, 0));
        _linear = new Vector<float>(1 / (1 + RagdollPhysics.LinearDamping * dt));
        _angular = new Vector<float>(1 / (1 + RagdollPhysics.AngularDamping * dt));
        _maxSpeedSquared = new Vector<float>(RagdollPhysics.MaxSpeed * RagdollPhysics.MaxSpeed);
        _maxSpinSquared = new Vector<float>(RagdollPhysics.MaxSpin * RagdollPhysics.MaxSpin);
    }

    /// <summary>
    /// Adds gravity, damps, then caps the speed and the spin.
    /// </summary>
    public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia,
        Vector<int> integrationMask,
        int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity)
    {
        velocity.Linear = (velocity.Linear + _gravityDt) * _linear;
        velocity.Angular *= _angular;

        // A body is never faster than the ground can catch (see RagdollPhysics.MaxSpeed): a joint pushed past its limits would otherwise fling a limb
        // through the terrain.
        var speedSquared = Vector3Wide.Dot(velocity.Linear, velocity.Linear);
        var keep = Vector.ConditionalSelect(Vector.GreaterThan(speedSquared, _maxSpeedSquared), Vector.SquareRoot(_maxSpeedSquared / speedSquared),
            Vector<float>.One);
        velocity.Linear *= keep;
        var spinSquared = Vector3Wide.Dot(velocity.Angular, velocity.Angular);
        velocity.Angular *= Vector.ConditionalSelect(Vector.GreaterThan(spinSquared, _maxSpinSquared),
            Vector.SquareRoot(_maxSpinSquared / spinSquared), Vector<float>.One);
    }
}

/// <summary>
/// The physics scene of the ragdolls: a Bepu simulation stepped on the calling thread only (no thread dispatcher, so the result is the same whatever
/// the world's thread count), the ragdoll bodies, and static ground and building tiles made around the moving bodies. The scene settings follow the
/// game's PhysX scene where Bepu has a match (docs/game/ragdolls.md, "Middleware and scene").
/// </summary>
internal sealed class RagdollPhysics : IDisposable
{
    #region The scene

    /// <summary>
    /// Gravity in units/s² down, the linear and angular damping per second, and the contact friction (4: see <see cref="ContactRules"/>).
    /// </summary>
    public const float Gravity = 98.1f, LinearDamping = 0.05f, AngularDamping = 0.01f, Friction = 4;
    /// <summary>
    /// The largest speed a contact pushes bodies apart with (engine choice: 2 m/s).
    /// </summary>
    public const float RecoverySpeed = 20;
    /// <summary>
    /// The fastest a body may move, in units per second, and the speculative margin of its collidable. The ground is a one-sided triangle mesh: a
    /// body that gets more than its own radius past it in one 1/30 s tick has no contact left (it is behind the face) and falls on for ever. Bepu
    /// only makes contacts within the margin, so the margin must reach a whole tick of the fastest motion (engine choice; 20 m/s is a fall of 20 m,
    /// far more than any in the game, and only a joint gone wrong gets there).
    /// </summary>
    public const float MaxSpeed = 200, SpeculativeMargin = 8;
    /// <summary>
    /// The fastest a body may turn, in radians per second: PhysX's default NX_MAX_ANGULAR_VELOCITY (7), which the game leaves: its bodies' own
    /// maximum is -1 (= the global one) and the SDK parameter is never set (docs/game/ragdolls.md "Limits of motion").
    /// </summary>
    public const float MaxSpin = 7;

    /// <summary>
    /// Solver substeps per tick and velocity iterations per substep: 4 substeps at 30 Hz is 120 Hz, finer than PhysX's 1/60 s maximum step (engine
    /// choice).
    /// </summary>
    const int Substeps = 4, Iterations = 2;
    /// <summary>
    /// Constraint batches before Bepu puts a body's further constraints in its sequential fallback batch (its default is 64). Bepu 2.4.0 throws in
    /// the narrow phase's flush when the fallback's last constraint on a dynamic body goes in the same flush as one on a kinematic body (it empties
    /// its count table, then looks the kinematic up in it), which a corpse heap of a big battle reaches; no body gets this many constraints, so the
    /// fallback is never used. Only lists of this length are allocated for it.
    /// </summary>
    const int FallbackBatches = 1024;
    /// <summary>
    /// The longest step the original's physics takes (<c>FUN_1407dd060</c>: <c>DAT_1416fb690</c> = 0.04 s, <b>Verified</b>).
    /// </summary>
    public const float MaxStep = 0.04f;

    /// <summary>
    /// The memory pool of the simulation.
    /// </summary>
    public readonly BufferPool Pool = new();
    /// <summary>
    /// The Bepu simulation.
    /// </summary>
    public readonly BepuPhysics.Simulation Simulation;
    /// <summary>
    /// The bodies' collision tags.
    /// </summary>
    readonly CollidableProperty<BodyTag> _tags;
    /// <summary>
    /// The static ground and building tiles round the moving bodies.
    /// </summary>
    public readonly StaticTiles Tiles;

    /// <summary>
    /// Makes the deterministic simulation with the contact rules and integration.
    /// </summary>
    public RagdollPhysics()
    {
        _tags = new CollidableProperty<BodyTag>(Pool);
        var buildingStatics = new HashSet<int>();
        Simulation = BepuPhysics.Simulation.Create(Pool, new ContactRules { Tags = _tags, BuildingStatics = buildingStatics }, new Integration(),
            new SolveDescription(Iterations, Substeps, FallbackBatches));
        Simulation.Deterministic = true;
        Tiles = new StaticTiles(Simulation, Pool, buildingStatics);
    }

    /// <summary>
    /// The collidable of a ragdoll body of <paramref name="shape"/>.
    /// </summary>
    public static CollidableDescription Collidable(TypedIndex shape) => new(shape, SpeculativeMargin);

    /// <summary>
    /// The step of one world tick (docs/game/ragdolls.md "Stepping"): the original's physics gets the frame's real elapsed time, not the
    /// game-speed-scaled one (<c>FUN_140788a00</c>), so a tick of <paramref name="tickSeconds"/> game seconds at <paramref name="speed"/> times real
    /// time is a real step of tickSeconds / speed, clamped to <see cref="MaxStep"/>.
    /// </summary>
    public static float StepOf(float tickSeconds, float speed) => MathF.Min(tickSeconds / (speed >= 1 ? speed : 1), MaxStep);

    /// <summary>
    /// The constant velocity that sweeps a kinematic body from <paramref name="from"/> to <paramref name="to"/> in <paramref name="dt"/> seconds:
    /// shortest-path spin using <see cref="StrictMathF.Atan2"/> so small turns are kept and the result is deterministic across platforms.
    /// </summary>
    internal static BodyVelocity DriveVelocity(RigidPose from, RigidPose to, float dt)
    {
        var turn = Quaternion.Normalize(to.Orientation * Quaternion.Conjugate(from.Orientation));
        if (turn.W < 0) turn = -turn;
        var axis = new Vector3(turn.X, turn.Y, turn.Z);
        float sin = axis.Length();
        var spin = sin > 1e-6f ? axis / sin * (2 * StrictMathF.Atan2(sin, turn.W) / dt) : Vector3.Zero;
        return new BodyVelocity((to.Position - from.Position) / dt, spin);
    }

    /// <summary>
    /// Steps the bodies, on <paramref name="threads"/> when given (<see cref="BepuPhysics.Simulation.Deterministic"/> is on, so the result does not
    /// depend on them).
    /// </summary>
    public void Step(float dt, IThreadDispatcher? threads = null) => Simulation.Timestep(dt, threads);

    /// <summary>
    /// The collision tag of <paramref name="body"/>.
    /// </summary>
    public ref BodyTag Tag(BodyHandle body) => ref _tags[body];

    /// <summary>
    /// Adds a body with its collision tag.
    /// </summary>
    public BodyHandle AddBody(in BodyDescription description, BodyTag tag)
    {
        var handle = Simulation.Bodies.Add(description);
        _tags.Allocate(handle) = tag;
        return handle;
    }

    /// <summary>
    /// Frees the simulation and its memory.
    /// </summary>
    public void Dispose()
    {
        Simulation.Dispose();
        Pool.Clear();
    }

    #endregion

    #region Warm-up

    /// <summary>
    /// Whether the warm-up was started (1: yes).
    /// </summary>
    static int s_warmed;

    /// <summary>
    /// Once per process, on a worker: a throwaway scene with every shape, joint and kind of contact the ragdolls use, stepped and frozen as a ragdoll
    /// is. The game compiles each method once, fully optimised, on its first call (no tiering, DECISIONS 19): without this the tick that first moved
    /// a ragdoll compiled Bepu's solver and collision code, 200-250 ms, and the next ones 10-60 ms more (docs/bench.md "Play benchmark").
    /// </summary>
    public static void WarmUpOnce()
    {
        if (Interlocked.Exchange(ref s_warmed, 1) == 0) Task.Run(WarmUp);
    }

    /// <summary>
    /// Runs the warm-up scene; a failure is ignored.
    /// </summary>
    static void WarmUp()
    {
        try
        {
            // Declared first so it outlives the physics: the pair cache keeps worker caches in the dispatcher's thread pools, read by every later
            // step (single-threaded too) and freed when the simulation is disposed (disposed first, it was a use after free: a rare crash).
            using var threads = new ThreadDispatcher(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));
            using var physics = new RagdollPhysics();
            var simulation = physics.Simulation;
            physics.Tiles.Cover(new Vector3(16, 0, 16), 20, new WarmUpEnvironment(), 0);
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = 0; i < 8; i++) corners[i] = new Vector3((i & 1) - 0.5f, ((i >> 1) & 1) - 0.5f, ((i >> 2) & 1) - 0.5f) * 2;
            var hull = new ConvexHull(corners, physics.Pool, out _);
            (TypedIndex Shape, BodyInertia Inertia)[] shapes =
            [
                (simulation.Shapes.Add(new Sphere(1)), new Sphere(1).ComputeInertia(1)),
                (simulation.Shapes.Add(new Capsule(0.6f, 2.5f)), new Capsule(0.6f, 2.5f).ComputeInertia(1)),
                (simulation.Shapes.Add(new Box(2, 1.5f, 2.5f)), new Box(2, 1.5f, 2.5f).ComputeInertia(1)),
                (simulation.Shapes.Add(hull), hull.ComputeInertia(1)),
            ];
            var spring = new SpringSettings(30, 1);
            var joints = new List<ConstraintHandle>();
            var bodies = new List<BodyHandle>();

            // Three chains of five, piled on each other, the ground and the building's corner; the first body of the first is pinned
            // (kinematic, moving).
            AddChains(physics, shapes, spring, joints, bodies);

            // Single-threaded, then on a dispatcher as RagdollSystem steps with more than one world thread: Bepu's multithreaded solver and broad
            // phase are code paths of their own (they still compiled 50 ms in the first moving tick with the single-threaded warm-up alone).
            for (int tick = 0; tick < 45; tick++) physics.Step(1 / 30f);
            for (int tick = 0; tick < 45; tick++) physics.Step(1 / 30f, threads);

            // Frozen as RagdollSystem.Freeze does: the joints go, the bodies stop and turn kinematic; then the tiles are swept away.
            foreach (var joint in joints) simulation.Solver.Remove(joint);
            foreach (var handle in bodies)
            {
                var body = simulation.Bodies.GetBodyReference(handle);
                body.Velocity = default;
                if (!body.Kinematic) body.BecomeKinematic();
            }

            for (int tick = 0; tick < 5; tick++) physics.Step(1 / 30f);
            physics.Tiles.Sweep(StaticTiles.TileLife + 1);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"warning   the ragdoll warm-up failed: {e.Message}");
        }
    }

    /// <summary>
    /// Three chains of five, piled on each other, the ground and the building's corner; the first body of the first is pinned (kinematic,
    /// moving). Each joint kind the ragdolls use joins them.
    /// </summary>
    static void AddChains(RagdollPhysics physics, (TypedIndex Shape, BodyInertia Inertia)[] shapes, SpringSettings spring,
        List<ConstraintHandle> joints, List<BodyHandle> bodies)
    {
        var simulation = physics.Simulation;
        for (int r = 0; r < 3; r++)
        {
            var chain = new BodyHandle[5];
            for (int b = 0; b < chain.Length; b++)
            {
                var (shape, inertia) = shapes[(b + r) % shapes.Length];
                var pose = new RigidPose(new Vector3(8 + 3 * r + 1.6f * b, 2 + 2.5f * r, 10 + 0.5f * b),
                    SimRotation.AroundAxis(Vector3.UnitY, r)
                    * SimRotation.AroundAxis(Vector3.UnitX, 0.3f * b)
                    * SimRotation.AroundAxis(Vector3.UnitZ, 0.2f));
                var activity = new BodyActivityDescription(0.01f);
                var description = r == 0 && b == 0
                    ? BodyDescription.CreateKinematic(pose, new BodyVelocity(new Vector3(6, 0, 0)), Collidable(shape), activity)
                    : BodyDescription.CreateDynamic(pose, inertia, Collidable(shape), activity);
                bodies.Add(chain[b] = physics.AddBody(description,
                    new BodyTag { Ragdoll = r + 1, Index = b, Joined = (b > 0 ? 1UL << (b - 1) : 0) | (b < 4 ? 1UL << (b + 1) : 0) }));
            }

            var solver = simulation.Solver;
            joints.Add(solver.Add(chain[0], chain[1],
                new Hinge { LocalOffsetA = new(0.8f, 0, 0), LocalHingeAxisA = Vector3.UnitZ, LocalOffsetB = new(-0.8f, 0, 0),
                    LocalHingeAxisB = Vector3.UnitZ, SpringSettings = spring }));
            joints.Add(solver.Add(chain[0], chain[1],
                new TwistLimit { LocalBasisA = Quaternion.Identity, LocalBasisB = Quaternion.Identity, MinimumAngle = -0.5f, MaximumAngle = 0.5f,
                    SpringSettings = spring }));
            joints.Add(solver.Add(chain[1], chain[2],
                new BallSocket { LocalOffsetA = new(0.8f, 0, 0), LocalOffsetB = new(-0.8f, 0, 0), SpringSettings = spring }));
            joints.Add(solver.Add(chain[1], chain[2],
                new SwingLimit { AxisLocalA = Vector3.UnitX, AxisLocalB = Vector3.UnitX, MaximumSwingAngle = 0.6f, SpringSettings = spring }));
            joints.Add(solver.Add(chain[1], chain[2],
                new TwistLimit { LocalBasisA = Quaternion.Identity, LocalBasisB = Quaternion.Identity, MinimumAngle = -0.3f, MaximumAngle = 0.3f,
                    SpringSettings = spring }));
            joints.Add(solver.Add(chain[2], chain[3],
                new Weld { LocalOffset = new(1.6f, 0, 0), LocalOrientation = Quaternion.Identity, SpringSettings = spring }));
            joints.Add(solver.Add(chain[3], chain[4],
                new BallSocket { LocalOffsetA = new(0.8f, 0, 0), LocalOffsetB = new(-0.8f, 0, 0), SpringSettings = spring }));
        }
    }

    /// <summary>
    /// The warm-up's ground (gently waved) and building (a box standing on it).
    /// </summary>
    sealed class WarmUpEnvironment : IRagdollEnvironment
    {
        /// <summary>
        /// A gently waved ground.
        /// </summary>
        public float GroundHeight(float x, float z, float nearY) => 0.3f * StrictMathF.Sin(0.4f * x) * StrictMathF.Cos(0.3f * z);

        /// <summary>
        /// A box standing on the ground at (14, 14), 6 by 4 by 6.
        /// </summary>
        public bool Buildings(Vector3 min, Vector3 max, List<Vector3> triangles)
        {
            static Vector3 P(int i) => new(i & 1, (i >> 1) & 1, (i >> 2) & 1);
            int[] faces = [0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3];
            foreach (int i in faces) triangles.Add(new Vector3(14, 0, 14) + P(i) * new Vector3(6, 4, 6));
            return true;
        }
    }

    #endregion
}

/// <summary>
/// What ragdolls fall onto: the ground height (the terrain, or a floor near <c>nearY</c>) and the collision triangles of the buildings in a box. The
/// host gives the real terrain and the buildings' collision files; without one, <see cref="WalkabilityEnvironment"/> uses the world's walkable ground
/// and no buildings.
/// </summary>
public interface IRagdollEnvironment
{
    /// <summary>
    /// This thread's list behind the default <see cref="VisitBuildings"/>.
    /// </summary>
    [ThreadStatic]
    private static List<Vector3>? s_visitScratch;

    /// <summary>
    /// The ground height at (<paramref name="x"/>, <paramref name="z"/>): the terrain, or a floor near <paramref name="nearY"/>.
    /// </summary>
    float GroundHeight(float x, float z, float nearY);
    /// <summary>
    /// Whether <paramref name="point"/> lies inside an intact building whose interior mask cuts the terrain (a basement or sunken room).
    /// </summary>
    bool IsInsideCutInterior(Vector3 point) => false;
    /// <summary>
    /// Changes whenever the buildings' collision changed (a building placed, removed or ruined at run time): tiles built from an older one are built
    /// again.
    /// </summary>
    int Generation => 0;
    /// <summary>
    /// Changes whenever the ground changed (a terrain patch set or removed, docs/game/terrain-patches.md): tiles whose ground was built at an older one
    /// are built again.
    /// </summary>
    int GroundGeneration => 0;
    /// <summary>
    /// Adds the triangles (three points each, world space, any winding) of the building collision between <paramref name="min"/> and
    /// <paramref name="max"/> (X and Z).
    /// </summary>
    /// <returns>False while some of them are not known yet (being read): the tile asks again.</returns>
    bool Buildings(Vector3 min, Vector3 max, List<Vector3> triangles);
    /// <summary>
    /// The triangles of collision groups 23..26 only (passable parts, buildings paths ignore) between the corners, what the weather's shelter ray
    /// tests; the same meaning of the result. Environments without them answer with the ordinary buildings.
    /// </summary>
    bool Roofs(Vector3 min, Vector3 max, List<Vector3> triangles) => Buildings(min, max, triangles);
    /// <summary>
    /// Adds the triangles of the foliage collision (rocks and trees with a collision file, walkable or not, plus cutter posts) between
    /// <paramref name="min"/> and <paramref name="max"/> (X and Z); the same meaning of the result. Ragdolls ask only for group-14 foliage via
    /// <see cref="WalkableFoliage"/> (non-walkable group-6 foliage is skipped, docs/game/ragdolls.md "Collision groups"); a mod's bodies may ask for
    /// all foliage (<see cref="Physics.StaticTiles.IncludeFoliage"/>). Environments without it add none.
    /// </summary>
    bool Foliage(Vector3 min, Vector3 max, List<Vector3> triangles) => true;
    /// <summary>
    /// Adds the triangles of the group-14 foliage collision (<c>FOLIAGE_MESH</c> with <c>walkable</c> or a resource <c>building type</c>: walkable
    /// rocks, swamp tree domes, resource nodes) between <paramref name="min"/> and <paramref name="max"/> (X and Z); the same meaning of the result.
    /// Outdoor ragdolls (group 3) collide with them as with map features (<see cref="Features"/>), while indoor ragdolls (group 4) skip them
    /// (docs/game/ragdolls.md "Collision groups"). Environments without them add none.
    /// </summary>
    bool WalkableFoliage(Vector3 min, Vector3 max, List<Vector3> triangles) => true;
    /// <summary>
    /// Adds the triangles of the map features' collision (<c>features.dat</c>, collision group 14: rocks, cliffs, statues, bridges) between
    /// <paramref name="min"/> and <paramref name="max"/> (X and Z); the same meaning of the result. Environments without them add none.
    /// </summary>
    bool Features(Vector3 min, Vector3 max, List<Vector3> triangles) => true;
    /// <summary>
    /// Hands <paramref name="visitor"/> the triangles <see cref="Buildings"/> (<see cref="Roofs"/> for <paramref name="roofs"/>) would add, in the
    /// same order, a run at a time; the same meaning of the result. This default copies them into a list of the thread's (the line tests,
    /// <see cref="Combat.SolidHits"/>, read <see cref="Navigation.RagdollGeometry"/>'s cells in place instead). The visitor must not ask again.
    /// </summary>
    bool VisitBuildings<TVisitor>(Vector3 min, Vector3 max, bool roofs, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor
    {
        var list = s_visitScratch ??= [];
        list.Clear();
        bool ready = roofs ? Roofs(min, max, list) : Buildings(min, max, list);
        visitor.Visit(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list));

        return ready;
    }
    /// <summary>
    /// Hands <paramref name="visitor"/> the triangles <see cref="Features"/> would add, in the same order, a run at a time.
    /// </summary>
    bool VisitFeatures<TVisitor>(Vector3 min, Vector3 max, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor
    {
        var list = s_visitScratch ??= [];
        list.Clear();
        bool ready = Features(min, max, list);
        visitor.Visit(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list));

        return ready;
    }
    /// <summary>
    /// Hands <paramref name="visitor"/> the triangles of the foliage objects' own collision between the corners (collision groups 6 and 14: rocks
    /// and trunks with a collision file, walkable foliage; not the posts <see cref="Foliage"/> adds for a mod's bodies), what the original's bolts
    /// meet (its indoor sight rays too); the same meaning of the result. Environments without it hand none.
    /// </summary>
    bool VisitFoliage<TVisitor>(Vector3 min, Vector3 max, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor => true;
    /// <summary>
    /// Hands <paramref name="visitor"/> the triangles <see cref="WalkableFoliage"/> would add, in the same order, a run at a time.
    /// </summary>
    bool VisitWalkableFoliage<TVisitor>(Vector3 min, Vector3 max, ref TVisitor visitor) where TVisitor : struct, ITriangleVisitor
    {
        var list = s_visitScratch ??= [];
        list.Clear();
        bool ready = WalkableFoliage(min, max, list);
        visitor.Visit(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list));

        return ready;
    }
    /// <summary>
    /// Whether the collision of the buildings, map features and foliage placed in <paramref name="zone"/> has been read (a failed reading counts as
    /// read, with none), starting the reading when it was not asked for yet. A zone loads only once this holds. Environments that always know
    /// theirs answer true.
    /// </summary>
    bool ZoneRead(ZoneCoordinate zone) => true;
    /// <summary>
    /// Adds the triangles of one building's own collision, those <see cref="Buildings"/> holds for it: the placement nearest
    /// <paramref name="near"/> whose key or instance id is <paramref name="id"/>. False when none is found; environments without placements find
    /// none.
    /// </summary>
    bool BuildingTriangles(string id, Vector3 near, List<Vector3> triangles) => false;
    /// <summary>
    /// The requested and loaded zones, whose building collision must stay read while they are requested or loaded (never dropped to make room).
    /// </summary>
    void HoldZones(IReadOnlyCollection<ZoneCoordinate> zones)
    {
    }
}

/// <summary>
/// Takes building collision triangles a run at a time (<see cref="IRagdollEnvironment.VisitBuildings"/>).
/// </summary>
public interface ITriangleVisitor
{
    /// <summary>
    /// Takes a run of triangles (three points each, world space, any winding); the span is valid only during the call.
    /// </summary>
    void Visit(ReadOnlySpan<Vector3> triangles);
}

/// <summary>
/// The stand-in environment: the world's walkable ground, no buildings.
/// </summary>
public sealed class WalkabilityEnvironment(IWalkability walkability) : IRagdollEnvironment
{
    /// <summary>
    /// The walkable ground.
    /// </summary>
    public float GroundHeight(float x, float z, float nearY) => walkability.GroundHeight(x, z, nearY);
    /// <summary>
    /// No buildings: always known, none added.
    /// </summary>
    public bool Buildings(Vector3 min, Vector3 max, List<Vector3> triangles) => true;
}