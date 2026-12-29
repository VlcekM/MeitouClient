using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The parts that turn by themselves (<see cref="RotorSpec"/>, the original's <c>RotatingEnt</c>; docs/game/buildings-production.md "Rotating parts",
/// docs/render-objects.md "Rotating parts"). A part's state is made the first time one of its meshes is drawn (the original makes the entity with the
/// building's physics) and dropped when none has been drawn for <see cref="KeepFrames"/> frames. Each frame <see cref="Advance"/> moves
/// them all, before any is drawn, so a head and the blades hanging from it read the same angles.
/// </summary>
public sealed class RotatingParts
{
    /// <summary>
    /// Frames a part's state outlives its last drawing (its zone unloaded: made again from its start when it comes back, as the original makes the
    /// entity again).
    /// </summary>
    public const int KeepFrames = 600;

    /// <summary>
    /// By placement, part and pivot (a part record used twice in one building is two parts).
    /// </summary>
    readonly Dictionary<(string Placement, string Part, Vector3 Pivot), RotorState> _rotors = [];

    /// <summary>
    /// The states <see cref="Advance"/> drops this frame (kept to reuse its storage).
    /// </summary>
    readonly List<(string, string, Vector3)> _rotorsGone = [];

    /// <summary>
    /// The wind at a place (x, z): speed in units/s and the unit direction it blows along in (x, z). Null: no wind (wind parts stand still).
    /// </summary>
    public Func<float, float, (float Speed, Vector2 Direction)>? Wind { get; set; }

    /// <summary>
    /// What a building's ROTATION_OUTPUT parts turn by (<c>getOutputBasedRotationSpeedMult</c>), asked with one of its meshes. Null: 1, the plain
    /// building's.
    /// </summary>
    public Func<PlacedMesh, float>? Output { get; set; }

    /// <summary>
    /// Whether a building is not built (a construction site): its parts stand still, as the original turns them only in a built building's update.
    /// Null: all are built.
    /// </summary>
    public Func<PlacedMesh, bool>? Unbuilt { get; set; }

    /// <summary>
    /// The number of <see cref="Advance"/> calls so far: a mesh under a rotor is posed again when its pose is from an older frame.
    /// </summary>
    public long Frame { get; private set; }

    /// <summary>
    /// One turning part's state: its turn so far and, for a head, the turn in progress and the wind it last heard.
    /// </summary>
    sealed class RotorState(RotorSpec spec, PlacedMesh placed, Vector3 pivot)
    {
        /// <summary>
        /// The part's turning.
        /// </summary>
        public readonly RotorSpec Spec = spec;

        /// <summary>
        /// The mesh the state was made with (asked for its building's output and whether it is built).
        /// </summary>
        public readonly PlacedMesh Placed = placed;

        /// <summary>
        /// The joint's pivot (where the wind is asked); a carried part's, where it is this frame.
        /// </summary>
        public Vector3 Pivot = pivot;

        /// <summary>
        /// A carried part's turn from where it was laid out (<see cref="Turn(PlacedMesh, in TurnJoint, in Matrix4x4)"/>): a head hears the wind in
        /// it. Null: it stands as laid out.
        /// </summary>
        public Quaternion? Carried;

        /// <summary>
        /// Functions 1 to 3: the turn about the axis since the part first moved (the original sets the orientation to it, from 0); a head: its angle,
        /// from its start.
        /// </summary>
        public float Angle;

        /// <summary>
        /// Whether the part has turned since it was made.
        /// </summary>
        public bool Moved;

        /// <summary>
        /// Whether a head has heard the weather once.
        /// </summary>
        public bool Notified;

        /// <summary>
        /// A head's turn in progress: the slerp's ends, its time so far and its length.
        /// </summary>
        public float From, To, Elapsed, Duration;

        /// <summary>
        /// The wind speed a head last heard.
        /// </summary>
        public float WindSpeed;

        /// <summary>
        /// The wind direction a head last heard.
        /// </summary>
        public Vector2 WindDirection;

        /// <summary>
        /// The <see cref="Frame"/> one of the part's meshes was last drawn.
        /// </summary>
        public long Seen;
    }

    /// <summary>
    /// One frame of every part's turning by <paramref name="dt"/> game seconds (0 while paused; <c>RotatingEnt::update</c> with the frame time
    /// <c>DAT_142133798</c>, <b>Verified</b>): ROTATION_CONSTANT at its maximum speed, ROTATION_OUTPUT at (max − min) × the building's
    /// <see cref="Output"/>, ROTATION_WIND_SPEED at its wind speed, all from angle 0 once moving; a ROTATION_WIND_DIRECTION head turns toward
    /// the wind (<see cref="RotorSpec.HeadAngle"/>) whenever the wind there changes, as described at <see cref="StepHead"/>.
    /// </summary>
    public void Advance(float dt)
    {
        Frame++;
        _rotorsGone.Clear();
        foreach (var (key, r) in _rotors)
        {
            if (Frame - r.Seen > KeepFrames)
            {
                _rotorsGone.Add(key);
                continue;
            }
            if (Unbuilt?.Invoke(r.Placed) == true) continue;

            var spec = r.Spec;
            if (spec.Function == RotorSpec.WindDirection)
            {
                StepHead(r, dt);
                continue;
            }
            float speed = spec.Function switch
            {
                RotorSpec.Constant => spec.SpeedMax,
                RotorSpec.Output => (spec.SpeedMax - spec.SpeedMin) * (Output?.Invoke(r.Placed) ?? 1),
                _ => Wind is { } wind ? spec.WindSpeedAt(wind(r.Pivot.X, r.Pivot.Z).Speed) : 0,
            };
            if (speed == 0) continue;

            r.Angle = MathF.IEEERemainder(r.Angle + speed * dt, MathF.Tau);
            r.Moved = true;
        }
        foreach (var key in _rotorsGone) _rotors.Remove(key);
    }

    /// <summary>
    /// The turn of a rotor joint from its placement (its angle less its start), making its state the first time.
    /// </summary>
    public float Turn(PlacedMesh placed, in TurnJoint joint)
    {
        var spec = joint.Rotor!;
        var key = (placed.PlacementId, joint.PartId, joint.Pivot);
        if (!_rotors.TryGetValue(key, out var r))
        {
            _rotors[key] = r = new RotorState(spec, placed, joint.Pivot) { Angle = spec.Function == RotorSpec.WindDirection ? spec.Start : 0,
                    Seen = Frame };
        }
        r.Seen = Frame;
        return TurnOf(r);
    }

    /// <summary>
    /// The turn now of a rotor joint of placement <paramref name="placement"/>, for what hangs from it without a mesh (a light); 0 while none of the
    /// joint's meshes has been drawn.
    /// </summary>
    public float TurnOf(string placement, in TurnJoint joint) => _rotors.TryGetValue((placement, joint.PartId, joint.Pivot), out var r) ? TurnOf(r) : 0;

    /// <summary>
    /// The turn of a part from its placement: its angle less its start, 0 until it first moves.
    /// </summary>
    static float TurnOf(RotorState r) => r.Moved || r.Spec.Function == RotorSpec.WindDirection ? r.Angle - r.Spec.Start : 0;

    /// <summary>
    /// The turn of a rotor joint of a part laid out at the origin and drawn carried at <paramref name="carried"/> (a mod's drawing of a building,
    /// Meitou): as <see cref="Turn(PlacedMesh, in TurnJoint)"/>, with the wind asked where the part is now and a head turning in the carried frame.
    /// </summary>
    public float Turn(PlacedMesh placed, in TurnJoint joint, in Matrix4x4 carried)
    {
        float turn = Turn(placed, joint);
        var r = _rotors[(placed.PlacementId, joint.PartId, joint.Pivot)];
        r.Pivot = Vector3.Transform(joint.Pivot, carried);
        if (Matrix4x4.Decompose(carried, out _, out var rotation, out _)) r.Carried = rotation;

        return turn;
    }

    /// <summary>
    /// The wind's direction as a head carried at <paramref name="carried"/> hears it: in the carried frame, in steps of <see cref="CarriedSteps"/>
    /// to a turn, so a carrier that only trembles does not start the head's turn again every frame.
    /// </summary>
    static Vector2 CarriedWind(Vector2 direction, Quaternion carried)
    {
        if (direction == Vector2.Zero) return direction;

        var local = Vector3.Transform(new Vector3(direction.X, 0, direction.Y), Quaternion.Conjugate(carried));
        float angle = MathF.Round(MathF.Atan2(local.Z, local.X) / MathF.Tau * CarriedSteps) / CarriedSteps * MathF.Tau;
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
    }

    /// <summary>
    /// The steps to a full turn a carried head hears the wind's direction in.
    /// </summary>
    const int CarriedSteps = 64;

    /// <summary>
    /// A head's frame (<c>RotatingEnt::weatherUpdated</c> and <c>update</c>, <b>Verified</b>): the original tells it the weather when it is made and
    /// on every frame the region's wind is changing; each time it starts a turn from where it is to the wind's angle, lasting |from − to| / max speed
    /// (the angles in (−π, π], not wrapped, so a turn across ±π takes longer than its short way). Each frame it stands at the short-way interpolation
    /// by elapsed / length while that is below 1, then the time steps on. A head without speed never turns.
    /// </summary>
    void StepHead(RotorState r, float dt)
    {
        var (speed, direction) = Wind?.Invoke(r.Pivot.X, r.Pivot.Z) ?? (0, Vector2.Zero);
        if (r.Carried is { } carried) direction = CarriedWind(direction, carried);
        if (!r.Notified || speed != r.WindSpeed || direction != r.WindDirection)
        {
            (r.Notified, r.WindSpeed, r.WindDirection) = (true, speed, direction);
            if (r.Spec.SpeedMax != 0 && direction != Vector2.Zero)
            {
                r.From = MathF.IEEERemainder(r.Angle, MathF.Tau);
                r.To = r.Spec.HeadAngle(direction);
                r.Elapsed = 0;
                r.Duration = MathF.Abs(r.From - r.To) / r.Spec.SpeedMax;
            }
        }
        if (!(r.Elapsed < r.Duration)) return;

        float u = Math.Clamp(r.Elapsed / r.Duration, 0, 1);
        r.Angle = r.From + MathF.IEEERemainder(r.To - r.From, MathF.Tau) * u;
        r.Elapsed += dt;
    }
}
