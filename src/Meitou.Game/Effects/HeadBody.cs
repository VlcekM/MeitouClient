using System.Numerics;

namespace Meitou.Game.Effects;

/// <summary>
/// A cut-off head as a rigid body (Meitou decapitation, docs/game/character-stats.md "Decapitation (Meitou)"): an ellipsoid of the head's size,
/// the shortest from ear to ear, its weight a little off its middle. It falls, lands with next to no bounce, rolls and rocks under friction and
/// comes to rest lying on a side, as such a body does; nothing of its motion is scripted. Display only: it is not in the physics scene and
/// meets one surface, the plane it is given.
/// </summary>
sealed class HeadBody
{
    #region State

    /// <summary>
    /// What a landing keeps of the speed into the ground, and the speed (units/s) under which it keeps none: a head thuds.
    /// </summary>
    const float Bounce = 0.12f, BounceLeast = 12;
    /// <summary>
    /// The friction of the head on what it lands on.
    /// </summary>
    const float Friction = 0.7f;
    /// <summary>
    /// What the head loses of its spin and of its speed per second while it touches (a head is no ball: ears, nose, jaw and hair take the roll
    /// out of it).
    /// </summary>
    const float SpinDrag = 4, SlideDrag = 3;
    /// <summary>
    /// The speed (units/s) and spin (radians/s) under which a head that lies as low as it can is at rest, once it has been for this long.
    /// </summary>
    const float RestSpeed = 0.5f, RestSpin = 0.9f, RestSeconds = 0.25f;
    /// <summary>
    /// A slow head balanced on an end or on its face is turned at this rate (radians/s2) the way that lets its weight down, by the angle
    /// <see cref="Probe"/> finds that way with: it then falls over by its own weight instead of standing.
    /// </summary>
    const float Tip = 25, Probe = 0.06f;

    /// <summary>
    /// Where its weight is, and its speed (units/s).
    /// </summary>
    public Vector3 Centre, Velocity;
    /// <summary>
    /// How it is turned from the way it was cut.
    /// </summary>
    public Quaternion Turn = Quaternion.Identity;
    /// <summary>
    /// Its spin (radians/s about the vector).
    /// </summary>
    public Vector3 Spin;
    /// <summary>
    /// Whether it has come to rest.
    /// </summary>
    public bool Resting;

    /// <summary>
    /// The head's own axes as it was cut (x from ear to ear, y to the crown, z to the face).
    /// </summary>
    readonly Quaternion _frame;
    /// <summary>
    /// The ellipsoid's half sizes along those axes, the way from the weight to its middle in them, and one over its moments of inertia per unit
    /// of mass about them (a solid ellipsoid's).
    /// </summary>
    readonly Vector3 _half, _middle, _turning;
    /// <summary>
    /// The seconds it has been slow and lying as low as it can.
    /// </summary>
    float _still;

    /// <summary>
    /// A head whose ellipsoid has its middle at <paramref name="middle"/>, the axes <paramref name="frame"/> and the half sizes
    /// <paramref name="half"/> along them, its weight <paramref name="weight"/> from that middle (in those axes).
    /// </summary>
    public HeadBody(Vector3 middle, Quaternion frame, Vector3 half, Vector3 weight, Vector3 velocity, Vector3 spin)
    {
        (_frame, _half, _middle) = (frame, half, -weight);
        _turning = new Vector3(5 / (half.Y * half.Y + half.Z * half.Z), 5 / (half.X * half.X + half.Z * half.Z),
            5 / (half.X * half.X + half.Y * half.Y));
        (Centre, Velocity, Spin) = (middle + Vector3.Transform(weight, frame), velocity, spin);
    }

    /// <summary>
    /// Where a point that was at <paramref name="then"/> when the head was cut, its weight then at <paramref name="centre"/>, is now.
    /// </summary>
    public Vector3 Carried(Vector3 then, Vector3 centre) => Centre + Vector3.Transform(then - centre, Turn);

    #endregion

    #region Motion

    /// <summary>
    /// One step over the plane through the point <paramref name="floor"/> high under the head, facing <paramref name="normal"/>: it falls and
    /// turns; where it touches it is stopped going in, gripped by friction and slowed, and it rests once it lies still as low as it can.
    /// </summary>
    public void Step(float dt, float floor, Vector3 normal)
    {
        if (Resting) return;

        Velocity.Y -= Debris.FallGravity * dt;
        Centre += Velocity * dt;
        float turned = Spin.Length() * dt;
        if (turned > 1e-7f) Turn = Quaternion.Normalize(Quaternion.Concatenate(Turn, Quaternion.CreateFromAxisAngle(Vector3.Normalize(Spin), turned)));

        var reach = Reach(normal, Turn);
        float above = Vector3.Dot(Centre + reach - new Vector3(Centre.X, floor, Centre.Z), normal);
        if (above > 0)
        {
            _still = 0;
            return;
        }

        Centre -= normal * above;
        Land(reach, normal);
        Settle(dt, normal);
    }

    /// <summary>
    /// The contact at <paramref name="reach"/> from the weight: the speed into the surface is taken (a hard landing gives a little back), then
    /// friction takes what it can of the slide there, which is what makes the head roll.
    /// </summary>
    void Land(Vector3 reach, Vector3 normal)
    {
        float into = Vector3.Dot(Velocity + Vector3.Cross(Spin, reach), normal);
        if (into >= 0) return;

        float push = -(1 + (into < -BounceLeast ? Bounce : 0)) * into / (1 + Yield(reach, normal));
        Push(normal * push, reach);

        var touching = Velocity + Vector3.Cross(Spin, reach);
        var slide = touching - normal * Vector3.Dot(touching, normal);
        float speed = slide.Length();
        if (speed < 1e-4f) return;

        var along = slide / speed;
        Push(-along * MathF.Min(speed / (1 + Yield(reach, along)), Friction * push), reach);
    }

    /// <summary>
    /// Slows a head that touches, and rests it once it is slow and lies as low as it can; one that is slow but balanced is tipped the way its
    /// weight goes down (<see cref="Tip"/>).
    /// </summary>
    void Settle(float dt, Vector3 normal)
    {
        Spin *= MathF.Exp(-SpinDrag * dt);
        Velocity *= MathF.Exp(-SlideDrag * dt);
        if (Velocity.Length() > RestSpeed || Spin.Length() > RestSpin)
        {
            _still = 0;
            return;
        }

        if (Lower(normal) is { } over)
        {
            Spin += over * (Tip * dt);
            _still = 0;
            return;
        }

        _still += dt;
        if (_still >= RestSeconds) (Velocity, Spin, Resting) = (Vector3.Zero, Vector3.Zero, true);
    }

    /// <summary>
    /// The level axis a small turn about which lets the weight down the most, null when the head lies as low as it can.
    /// </summary>
    Vector3? Lower(Vector3 normal)
    {
        var first = Vector3.Cross(normal, MathF.Abs(normal.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ);
        first = Vector3.Normalize(first);
        var second = Vector3.Cross(normal, first);
        float height = -Vector3.Dot(Reach(normal, Turn), normal), most = 1e-4f;
        Vector3? best = null;
        foreach (var axis in (ReadOnlySpan<Vector3>)[first, -first, second, -second])
        {
            var turned = Quaternion.Normalize(Quaternion.Concatenate(Turn, Quaternion.CreateFromAxisAngle(axis, Probe)));
            float lower = height + Vector3.Dot(Reach(normal, turned), normal);
            if (lower > most) (most, best) = (lower, axis);
        }

        return best;
    }

    /// <summary>
    /// From the weight to the ellipsoid's lowest point against <paramref name="normal"/>, were the head turned by <paramref name="turn"/>.
    /// </summary>
    Vector3 Reach(Vector3 normal, Quaternion turn)
    {
        var axes = Quaternion.Concatenate(_frame, turn);
        var own = Vector3.Transform(normal, Quaternion.Conjugate(axes));
        var wide = _half * _half * own;

        return Vector3.Transform(_middle - wide / MathF.Sqrt(Vector3.Dot(own, wide)), axes);
    }

    /// <summary>
    /// How much the turning of the head adds to the speed a unit push along <paramref name="way"/> at <paramref name="reach"/> gives that point
    /// (the push's own part is 1).
    /// </summary>
    float Yield(Vector3 reach, Vector3 way) => Vector3.Dot(way, Vector3.Cross(Turned(Vector3.Cross(reach, way)), reach));

    /// <summary>
    /// A push per unit of mass at <paramref name="reach"/> from the weight.
    /// </summary>
    void Push(Vector3 push, Vector3 reach)
    {
        Velocity += push;
        Spin += Turned(Vector3.Cross(reach, push));
    }

    /// <summary>
    /// The spin a turning push per unit of mass gives the head as it is turned now.
    /// </summary>
    Vector3 Turned(Vector3 push)
    {
        var axes = Quaternion.Concatenate(_frame, Turn);

        return Vector3.Transform(Vector3.Transform(push, Quaternion.Conjugate(axes)) * _turning, axes);
    }

    #endregion
}
