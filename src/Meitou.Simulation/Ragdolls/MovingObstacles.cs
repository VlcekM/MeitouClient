using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// Meitou (docs/modding.md "Carriers"): bodies of other simulations (a carrier's boxes, a ramp's plate) the ragdolls
/// meet in their scene, as kinematic compounds of boxes: set each tick to where the body is and how it moves, they push the ragdolls and carry them,
/// and nothing pushes them back. Keyed by their owner (<see cref="Carriers.CarrierId"/>); ragdolls already frozen (kinematic themselves) are passed through.
/// </summary>
public sealed class MovingObstacles
{
    /// <summary>
    /// The ragdolls' scene the obstacles are in.
    /// </summary>
    readonly RagdollPhysics _physics;

    /// <summary>
    /// The obstacles of <paramref name="physics"/>'s scene (made by <see cref="RagdollSystem.Obstacles"/>).
    /// </summary>
    internal MovingObstacles(RagdollPhysics physics) => _physics = physics;

    /// <summary>
    /// A box of an obstacle: its centre in the obstacle's space and its size.
    /// </summary>
    public readonly record struct Part(Vector3 Centre, Vector3 Size);

    /// <summary>
    /// How an obstacle moves what lies on it now, for the bodies on it (<see cref="RagdollSystem"/>): its jolt (g, as its owner measures it), its
    /// up's height (1 level), whether a part of it is shifting (a ramp moving) and whether it is moving at all.
    /// </summary>
    public readonly record struct Unrest(float Jolt, float UpY, bool Shifting, bool Moving);

    /// <summary>
    /// One obstacle in the scene: its body, the boxes its shape was made of, and where it is and how it moves now.
    /// </summary>
    sealed class Placed(BodyHandle body, Part[] parts)
    {
        /// <summary>
        /// Its kinematic body.
        /// </summary>
        public BodyHandle Body { get; } = body;
        /// <summary>
        /// The boxes its shape was made of.
        /// </summary>
        public Part[] Parts { get; } = parts;

        /// <summary>
        /// Its pose this tick.
        /// </summary>
        public RigidPose Pose;
        /// <summary>
        /// Its motion this tick.
        /// </summary>
        public BodyVelocity Velocity;
        /// <summary>
        /// Whether a step moved its body (<see cref="Drive"/>) since it was last set.
        /// </summary>
        public bool Driven;
        /// <summary>
        /// How it moves what lies on it now (<see cref="SetUnrest"/>).
        /// </summary>
        public Unrest Unrest = new(0, 1, false, false);
    }

    /// <summary>
    /// How far (units) a part's size may drift before the shape is made again (a ramp's plate stretching as it goes down).
    /// </summary>
    const float Remake = 0.5f;
    /// <summary>
    /// How far round an obstacle's parts a ragdoll's root counts as against it, and how far above its top as lying on it (units).
    /// </summary>
    const float Margin = 15, LyingReach = 12;

    /// <summary>
    /// The obstacles' bodies by the scene's number.
    /// </summary>
    readonly Dictionary<int, Placed> _bodies = [];
    /// <summary>
    /// The scene's number of each owner's obstacle (from 1; its shifting part's is the negative).
    /// </summary>
    readonly Dictionary<Carriers.CarrierId, int> _handles = [];
    /// <summary>
    /// The last number given.
    /// </summary>
    int _lastHandle;

    /// <summary>
    /// The obstacles in the scene.
    /// </summary>
    public int Count => _bodies.Count;

    /// <summary>
    /// Puts <paramref name="owner"/>'s boxes <paramref name="parts"/> (in its space) with its origin at <paramref name="origin"/> turned by
    /// <paramref name="rotation"/>, moving at <paramref name="linear"/> (its origin's speed) and spinning at <paramref name="angular"/>; made the
    /// first time, made again for other parts. With <paramref name="shifting"/> they are the obstacle's second body, a part that shifts on it (a
    /// ramp's plate): a body frozen onto the obstacle wakes when that part shifts under it (<see cref="Unrest.Shifting"/>).
    /// </summary>
    public void Set(Carriers.CarrierId owner, Part[] parts, Vector3 origin, Quaternion rotation, Vector3 linear, Vector3 angular,
        bool shifting = false)
    {
        if (!_handles.TryGetValue(owner, out int handle)) handle = _handles[owner] = ++_lastHandle;

        Set(shifting ? -handle : handle, parts, origin, rotation, linear, angular);
    }

    /// <summary>
    /// Sets how <paramref name="owner"/>'s obstacle moves what lies on it now (its body's and its shifting part's).
    /// </summary>
    public void SetUnrest(Carriers.CarrierId owner, Unrest unrest)
    {
        if (!_handles.TryGetValue(owner, out int handle)) return;
        if (_bodies.TryGetValue(handle, out var body)) body.Unrest = unrest;
        if (_bodies.TryGetValue(-handle, out var part)) part.Unrest = unrest;
    }

    /// <summary>
    /// Takes <paramref name="owner"/>'s obstacle (its body and its shifting part) out of the scene.
    /// </summary>
    public void Remove(Carriers.CarrierId owner)
    {
        if (!_handles.Remove(owner, out int handle)) return;

        Remove(handle);
        Remove(-handle);
    }

    /// <summary>
    /// The scene's number of <paramref name="owner"/>'s obstacle (0: it has none).
    /// </summary>
    internal int HandleOf(Carriers.CarrierId owner) => _handles.GetValueOrDefault(owner);

    /// <summary>
    /// <see cref="Set(Carriers.CarrierId, Part[], Vector3, Quaternion, Vector3, Vector3, bool)"/> by the scene's number.
    /// </summary>
    void Set(int owner, Part[] parts, Vector3 origin, Quaternion rotation, Vector3 linear, Vector3 angular)
    {
        if (_bodies.TryGetValue(owner, out var had) && !Same(had.Parts, parts))
        {
            Remove(owner);
            had = null;
        }

        had ??= _bodies[owner] = new Placed(Add(parts, origin, rotation, Math.Abs(owner)), parts);
        had.Pose = new RigidPose(origin, rotation);
        had.Velocity = new BodyVelocity(linear, angular);
        var body = _physics.Simulation.Bodies[had.Body];
        if (!had.Driven)
        {
            // No step moved it since it was last set: put it there (nothing is simulated round it to sweep through).
            body.Pose = had.Pose;
            body.Velocity = had.Velocity;
        }

        had.Driven = false;
        body.Awake = true;
    }

    /// <summary>
    /// Just before a step of <paramref name="dt"/> seconds: each obstacle given the velocity that takes it from where its body is to where it was
    /// last set (<see cref="Set"/>) over the step, so it sweeps there as one moving body and pushes what it meets instead of jumping into it
    /// (the owners step in game ticks and the ragdolls in steps of their own, so a set pose may be several ticks of motion away).
    /// </summary>
    public void Drive(float dt)
    {
        if (dt <= 0) return;

        foreach (var placed in _bodies.Values)
        {
            var body = _physics.Simulation.Bodies[placed.Body];
            var turn = Quaternion.Normalize(placed.Pose.Orientation * Quaternion.Conjugate(body.Pose.Orientation));
            if (turn.W < 0) turn = -turn;

            float half = StrictMathF.Acos(Math.Clamp(turn.W, -1, 1)), sin = StrictMathF.Sin(half);
            var spin = sin > 1e-5f ? new Vector3(turn.X, turn.Y, turn.Z) / sin * (2 * half / dt) : Vector3.Zero;
            body.Velocity = new BodyVelocity((placed.Pose.Position - body.Pose.Position) / dt, spin);
            body.Awake = true;
            placed.Driven = true;
        }
    }

    /// <summary>
    /// Where obstacle <paramref name="owner"/>'s body is in the ragdoll scene now (it reaches the pose last set over the next step,
    /// <see cref="Drive"/>), or null when it is not in the scene: what the bodies lying on it touch, so what those frozen onto it are kept
    /// against (kept against the pose set, they lay a tick's motion off the deck, inside the hull when it rose or pitched).
    /// </summary>
    internal RigidPose? PoseOf(int owner) =>
        _bodies.TryGetValue(owner, out var placed) ? _physics.Simulation.Bodies[placed.Body].Pose : null;

    /// <summary>
    /// How obstacle <paramref name="owner"/> moves what lies on it now, or null when it is not in the scene.
    /// </summary>
    internal Unrest? UnrestOf(int owner) => _bodies.TryGetValue(owner, out var placed) ? placed.Unrest : null;

    /// <summary>
    /// The velocity of obstacle <paramref name="owner"/>'s body at <paramref name="at"/> this tick (zero when it is not in the scene).
    /// </summary>
    internal Vector3 VelocityAt(int owner, Vector3 at) =>
        _bodies.TryGetValue(owner, out var placed)
            ? placed.Velocity.Linear + Vector3.Cross(placed.Velocity.Angular, at - placed.Pose.Position)
            : Vector3.Zero;

    /// <summary>
    /// Obstacle <paramref name="owner"/>'s body's spin this tick (zero when it is not in the scene).
    /// </summary>
    internal Vector3 SpinOf(int owner) => _bodies.TryGetValue(owner, out var placed) ? placed.Velocity.Angular : Vector3.Zero;

    /// <summary>
    /// Whether <paramref name="at"/> lies on or against obstacle <paramref name="owner"/> (<see cref="Touches(Vector3, bool)"/>'s test).
    /// </summary>
    internal bool Touches(int owner, Vector3 at)
    {
        if (!_bodies.TryGetValue(owner, out var placed)) return false;

        var local = Vector3.Transform(at - placed.Pose.Position, Quaternion.Conjugate(placed.Pose.Orientation));
        foreach (var part in placed.Parts)
            if (Near(part, local)) return true;

        return false;
    }

    /// <summary>
    /// The highest top face of an obstacle's boxes that the vertical line through <paramref name="at"/> crosses within <paramref name="reach"/> under
    /// it (and no more than <paramref name="reach"/> over it): the deck a falling root lands on, a tilted obstacle's plane taken along the line. False
    /// when it crosses none; <paramref name="owner"/> is then 0. Geometry only: the obstacles' bodies are not stepped.
    /// </summary>
    internal bool DeckUnder(Vector3 at, float reach, out int owner, out float height)
    {
        (owner, height) = (0, float.NegativeInfinity);
        foreach (var (number, placed) in _bodies)
        {
            var turn = Quaternion.Conjugate(placed.Pose.Orientation);
            var local = Vector3.Transform(at - placed.Pose.Position, turn);
            var up = Vector3.Transform(Vector3.UnitY, turn);
            if (up.Y < 0.2f) continue;

            foreach (var part in placed.Parts)
            {
                if (!Top(part, local, up, out float rise)) continue;

                float y = at.Y + rise;
                if (MathF.Abs(rise) <= reach && y > height) (owner, height) = (number, y);
            }
        }

        return owner != 0;
    }

    /// <summary>
    /// How far up (negative: down) the line through <paramref name="local"/> along <paramref name="up"/> (both in the obstacle's space) crosses the top
    /// face of <paramref name="part"/>; false when it passes beside it.
    /// </summary>
    static bool Top(Part part, Vector3 local, Vector3 up, out float rise)
    {
        float top = part.Centre.Y + part.Size.Y / 2;
        rise = (top - local.Y) / up.Y;
        var hit = local + up * rise - part.Centre;
        var half = part.Size / 2;

        return MathF.Abs(hit.X) <= half.X && MathF.Abs(hit.Z) <= half.Z;
    }

    /// <summary>
    /// Takes the body numbered <paramref name="owner"/> out of the scene.
    /// </summary>
    void Remove(int owner)
    {
        if (!_bodies.Remove(owner, out var had)) return;

        var shape = _physics.Simulation.Bodies[had.Body].Collidable.Shape;
        _physics.Simulation.Bodies.Remove(had.Body);
        _physics.Simulation.Shapes.RecursivelyRemoveAndDispose(shape, _physics.Pool);
    }

    /// <summary>
    /// Whether <paramref name="at"/> (a ragdoll's root) lies on or against an obstacle, moving or not: within <see cref="Margin"/> of one of its parts,
    /// or up to <see cref="LyingReach"/> over its top; with <paramref name="movingOnly"/>, only an obstacle that moves or shifts.
    /// </summary>
    public bool Touches(Vector3 at, bool movingOnly = false)
    {
        foreach (var placed in _bodies.Values)
        {
            if (movingOnly && !placed.Unrest.Moving && !placed.Unrest.Shifting) continue;

            var local = Vector3.Transform(at - placed.Pose.Position, Quaternion.Conjugate(placed.Pose.Orientation));
            foreach (var part in placed.Parts)
                if (Near(part, local)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the point <paramref name="local"/> (the obstacle's space) lies within <paramref name="part"/> grown by <see cref="Margin"/>, or up to
    /// <see cref="LyingReach"/> over its top.
    /// </summary>
    static bool Near(Part part, Vector3 local)
    {
        var d = local - part.Centre;
        var half = part.Size / 2 + new Vector3(Margin);
        return MathF.Abs(d.X) <= half.X && MathF.Abs(d.Z) <= half.Z && d.Y >= -half.Y && d.Y <= half.Y + LyingReach;
    }

    /// <summary>
    /// Whether two lists of parts are the same within <see cref="Remake"/>.
    /// </summary>
    static bool Same(Part[] a, Part[] b)
    {
        if (a.Length != b.Length) return false;

        for (int i = 0; i < a.Length; i++)
        {
            if (Vector3.DistanceSquared(a[i].Centre, b[i].Centre) > Remake * Remake) return false;
            if (Vector3.DistanceSquared(a[i].Size, b[i].Size) > Remake * Remake) return false;
        }

        return true;
    }

    /// <summary>
    /// A new kinematic compound of <paramref name="parts"/> that never sleeps, untagged (it meets every ragdoll).
    /// </summary>
    BodyHandle Add(Part[] parts, Vector3 origin, Quaternion rotation, int owner)
    {
        var shapes = _physics.Simulation.Shapes;
        _physics.Pool.Take<CompoundChild>(parts.Length, out var children);
        for (int i = 0; i < parts.Length; i++)
        {
            var size = parts[i].Size;
            children[i] = new CompoundChild { LocalPose = new RigidPose(parts[i].Centre), ShapeIndex = shapes.Add(new Box(size.X, size.Y, size.Z)) };
        }

        var shape = shapes.Add(new Compound(children.Slice(parts.Length)));
        var description = BodyDescription.CreateKinematic(new RigidPose(origin, rotation), RagdollPhysics.Collidable(shape),
            new BodyActivityDescription(-1));

        var body = _physics.AddBody(description, default);
        _physics.Tag(body).Obstacle = owner;
        return body;
    }
}
