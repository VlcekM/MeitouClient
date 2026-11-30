using System.Numerics;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// Meitou (docs/modding.md "Carriers"): a moving box that knocked a character down, as it was at the hit: its centre and turn, its half
/// size, the point its spin turns about, its motion, and how springy and how grippy the hit is. Each body of the ragdoll it starts takes its own
/// speed from it (<see cref="Hit"/>), so a body is thrown by the part of the box that met it.
/// </summary>
/// <param name="Centre">The box's centre (world units).</param>
/// <param name="Rotation">The box's turn.</param>
/// <param name="Half">The box's half size along its own axes.</param>
/// <param name="Pivot">The point the box's spin turns about (its centre of mass).</param>
/// <param name="Linear">The box's speed at <paramref name="Pivot"/> (world units/s).</param>
/// <param name="Angular">The box's spin (rad/s).</param>
/// <param name="Restitution">How much of the closing speed a body bounces off with (0: it moves on with the box).</param>
/// <param name="Grip">The share of the box's sliding speed across a body's contact that the body takes.</param>
/// <param name="Lift">The upward speed a met body takes, as a share of the closing speed.</param>
public readonly record struct RagdollStrike(Vector3 Centre, Quaternion Rotation, Vector3 Half, Vector3 Pivot, Vector3 Linear, Vector3 Angular,
    float Restitution, float Grip, float Lift)
{
    /// <summary>
    /// The moving obstacle whose body struck (its owner, <see cref="MovingObstacles"/>; none: no obstacle): the ragdoll it starts passes
    /// through that obstacle a moment (<see cref="RagdollSystem"/>), as it starts inside it.
    /// </summary>
    public Carriers.CarrierId Obstacle { get; init; }

    /// <summary>
    /// How far past its own reach a body still counts as met by the box (world units): a body above the box (the upper body over a low bonnet)
    /// stays out of it, so it takes only <see cref="Carry"/> of the throw and lags behind the legs the box sweeps away.
    /// </summary>
    const float Margin = 0.25f;
    /// <summary>
    /// The share of the throw a body the box does not meet takes (the joints drag it after the struck ones): enough that the upper body over a low
    /// bonnet leaves faster than the box and clears it, less than the legs, so the body tumbles (engine choice, by eye).
    /// </summary>
    const float Carry = 0.7f;

    /// <summary>
    /// The speed of a body at <paramref name="at"/> moving at <paramref name="own"/>, whose shape reaches <paramref name="reach"/> from its centre,
    /// after the box strikes the character: along the contact's horizontal normal it leaves at the box's speed there plus the bounce, across it
    /// takes the grip's share of the box's sliding speed, and it rises at the lift's share of the closing speed. A body the box does not meet
    /// takes <see cref="Carry"/> of that change; one the box does not close on keeps its own.
    /// </summary>
    public Vector3 Hit(Vector3 at, Vector3 own, float reach)
    {
        var box = Linear + Vector3.Cross(Angular, at - Pivot);
        var (normal, met) = Normal(at, reach, box - own);
        float closing = Vector3.Dot(box - own, normal);
        if (closing <= 0) return own;

        var across = box - own - normal * closing;
        across.Y = 0;
        var change = normal * ((1 + Restitution) * closing) + across * Grip + Vector3.UnitY * (Lift * closing);
        return own + change * (met ? 1 : Carry);
    }

    /// <summary>
    /// The contact's horizontal normal from the box toward a body at <paramref name="at"/>, and whether the box meets the body (it reaches within
    /// <paramref name="reach"/> + <see cref="Margin"/> of it). A body centre within the box's footprint (the hit is found a tick late, the box
    /// already into the character) goes out through the side or end it came in by, given the box's motion against it, <paramref name="closing"/>.
    /// </summary>
    (Vector3 Normal, bool Met) Normal(Vector3 at, float reach, Vector3 closing)
    {
        var turn = Quaternion.Conjugate(Rotation);
        var local = Vector3.Transform(at - Centre, turn);
        var away = local - Vector3.Clamp(local, -Half, Half);
        float most = reach + Margin;
        bool met = away.LengthSquared() <= most * most;

        var flat = new Vector3(away.X, 0, away.Z);
        if (flat.LengthSquared() < 1e-6f) flat = Entry(local, Vector3.Transform(closing, turn));
        var normal = Vector3.Transform(flat, Rotation);
        normal.Y = 0;
        return (normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitZ, met);
    }

    /// <summary>
    /// The outward normal (box space) of the side or end a point <paramref name="local"/> within the box's footprint came in by: the first one met
    /// going back along its motion against the box, which is the box's motion against it, <paramref name="closing"/> (box space); the nearest
    /// one when they do not move against each other.
    /// </summary>
    Vector3 Entry(Vector3 local, Vector3 closing)
    {
        float tx = Exit(local.X, closing.X, Half.X), tz = Exit(local.Z, closing.Z, Half.Z);
        if (float.IsPositiveInfinity(tx) && float.IsPositiveInfinity(tz))
            (tx, tz) = (Half.X - MathF.Abs(local.X), Half.Z - MathF.Abs(local.Z));
        if (tx < tz) return new Vector3(closing.X != 0 ? MathF.Sign(closing.X) : local.X < 0 ? -1 : 1, 0, 0);

        return new Vector3(0, 0, closing.Z != 0 ? MathF.Sign(closing.Z) : local.Z < 0 ? -1 : 1);
    }

    /// <summary>
    /// How long a point at <paramref name="at"/> on one axis, moving at <paramref name="speed"/> (the box's motion against it: the point goes back
    /// out the other way), takes to reach the box's side at <paramref name="half"/> it leaves by; infinity when it does not move along the axis.
    /// </summary>
    static float Exit(float at, float speed, float half) =>
        MathF.Abs(speed) < 1e-3f ? float.PositiveInfinity : (MathF.Sign(speed) * half - at) / speed;
}
