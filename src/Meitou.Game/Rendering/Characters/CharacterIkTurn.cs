using System.Numerics;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// How far a turning biped's hips trail behind its facing and how far it leans into the turn, for <see cref="CharacterIk"/>. The chest and the feet keep
/// the animation's facing; the hips swing through after them.
/// </summary>
internal struct CharacterIkTurn
{
    /// <summary>
    /// The furthest the hips trail (28 degrees) and the body leans (10 degrees), radians.
    /// </summary>
    public const float MaxHipLag = 0.489f, MaxLean = 0.175f;

    /// <summary>
    /// The time constant (seconds) of the critically damped spring that brings the hips round: at a steady turn they trail by this much of a second.
    /// </summary>
    const float HipLagTime = 0.14f;

    /// <summary>
    /// Radians of lean per unit of sideways acceleration (units per second squared; 98 is one g), and how fast (1/s) the lean follows it.
    /// </summary>
    const float LeanPerAcceleration = 0.00175f, LeanRate = 9f;

    /// <summary>
    /// The hips' yaw from the character's facing, radians (positive: about +Y).
    /// </summary>
    public float HipLag;

    /// <summary>
    /// The lean about the character's forward axis, radians (positive: the head toward -X, the character's right).
    /// </summary>
    public float Lean;

    /// <summary>
    /// The hips' own turning speed, radians per second.
    /// </summary>
    float _hipSpeed;

    /// <summary>
    /// Whether the hips or the body are turned far enough to see.
    /// </summary>
    public readonly bool Visible => MathF.Abs(HipLag) > 1e-3f || MathF.Abs(Lean) > 1e-3f;

    /// <summary>
    /// Advances by <paramref name="dt"/> seconds in which the character turned by <paramref name="turned"/> radians about +Y and moved at
    /// <paramref name="speed"/> units per second.
    /// </summary>
    public void Step(float turned, float speed, float dt)
    {
        if (dt <= 0 || !float.IsFinite(turned) || !float.IsFinite(speed)) return;

        // Critically damped, exact for any step: the hips chase a facing that has moved on by the turn.
        float omega = 2 / HipLagTime, decay = MathF.Exp(-omega * dt);
        float lag = HipLag - turned;
        float pull = (_hipSpeed + omega * lag) * dt;
        _hipSpeed = (_hipSpeed - omega * pull) * decay;
        HipLag = Math.Clamp((lag + pull) * decay, -MaxHipLag, MaxHipLag);

        float target = Math.Clamp(-speed * (turned / dt) * LeanPerAcceleration, -MaxLean, MaxLean);
        Lean += (target - Lean) * (1 - MathF.Exp(-LeanRate * dt));
    }

    /// <summary>
    /// The signed angle about +Y from <paramref name="from"/> to <paramref name="to"/> (horizontal parts), radians.
    /// </summary>
    public static float YawBetween(Vector3 from, Vector3 to) =>
        MathF.Atan2(from.Z * to.X - from.X * to.Z, from.X * to.X + from.Z * to.Z);
}
