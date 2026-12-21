using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Purely visual start-of-walk prediction for a replica session: advances a character's drawn position along its planned corridor while the server
/// has not yet moved it, then exponentially decays the residual offset once the server starts moving or the prediction cancels. Kept outside the
/// authoritative snapshot pair.
/// </summary>
internal sealed class WalkPrediction
{
    #region State

    /// <summary>
    /// Maximum world-unit lead distance ahead of the server's start position.
    /// </summary>
    const float MaxLead = 25f;

    /// <summary>
    /// Exponential decay time constant (real seconds) for blending out the residual visual offset.
    /// </summary>
    const float DecaySeconds = 0.15f;

    /// <summary>
    /// Residual offset length (world units) below which a shadow is dropped.
    /// </summary>
    const float ClearThreshold = 0.05f;

    /// <summary>
    /// Server jump distance (world units) above which a shadow clears immediately instead of decaying.
    /// </summary>
    const float MaxJump = 60f;

    /// <summary>
    /// Maximum real seconds a shadow leads before timing out into decay (e.g. a server-rejected order).
    /// </summary>
    const double MaxLeadSeconds = 1.5;

    /// <summary>
    /// Active visual shadows keyed by character id.
    /// </summary>
    readonly Dictionary<CharacterId, Shadow> _shadows = [];

    /// <summary>
    /// Scratch list of character ids removed during an <see cref="Advance"/> pass.
    /// </summary>
    readonly List<CharacterId> _expired = [];

    /// <summary>
    /// Per-character start-of-walk visual shadow.
    /// </summary>
    sealed class Shadow(Vector3 start, List<Vector3> path, float speed)
    {
        /// <summary>
        /// The character's server position when the order was sent.
        /// </summary>
        public Vector3 Start { get; } = start;

        /// <summary>
        /// The planned world waypoints.
        /// </summary>
        public List<Vector3> Path { get; } = path;

        /// <summary>
        /// Estimated movement speed in world units per game second.
        /// </summary>
        public float Speed { get; } = speed;

        /// <summary>
        /// Next waypoint index in <see cref="Path"/>.
        /// </summary>
        public int Waypoint { get; set; }

        /// <summary>
        /// Predicted world position while leading.
        /// </summary>
        public Vector3 VisualPosition { get; set; } = start;

        /// <summary>
        /// Distance already advanced along <see cref="Path"/> from <see cref="Start"/>.
        /// </summary>
        public float Travelled { get; set; }

        /// <summary>
        /// Real seconds elapsed while leading.
        /// </summary>
        public double Elapsed { get; set; }

        /// <summary>
        /// A replacement order retired the path. Hold the existing lead until server movement or the original timeout.
        /// </summary>
        public bool Holding { get; set; }

        /// <summary>
        /// True once the server moved the character, the lead timed out, or the prediction was cancelled.
        /// </summary>
        public bool Decaying { get; set; }

        /// <summary>
        /// Current visual offset added to the drawn position.
        /// </summary>
        public Vector3 Offset { get; set; }

        /// <summary>
        /// Interpolated server position used on the last frame of reconciliation.
        /// </summary>
        public Vector3 LastPosition { get; set; } = start;
    }

    #endregion

    #region Lifecycle

    /// <summary>
    /// Starts visual walk shadows for every character planned in <paramref name="prediction"/> that stands free in <paramref name="snapshot"/>.
    /// </summary>
    public void Begin(MovePrediction prediction, WorldSnapshot snapshot)
    {
        if (prediction.Paths.Count == 0) return;

        foreach (var c in snapshot.Characters)
        {
            if (!prediction.Paths.TryGetValue(c.Id, out var plan) || plan.Path.Count == 0) continue;

            // Steering can repeat the order on the next tick and again on release, before the first server step is visible.
            if (_shadows.TryGetValue(c.Id, out var existing))
            {
                existing.Holding = true;
                continue;
            }

            if (!CanWalk(c) || c.Position != plan.Start) continue;

            _shadows[c.Id] = new Shadow(plan.Start, plan.Path, EstimateSpeed(c));
        }
    }

    /// <summary>
    /// Transitions <paramref name="id"/>'s shadow into decay (or drops it immediately if its offset is negligible).
    /// </summary>
    public void Cancel(CharacterId id)
    {
        if (!_shadows.TryGetValue(id, out var shadow)) return;

        if (shadow.Offset.LengthSquared() < ClearThreshold * ClearThreshold)
        {
            _shadows.Remove(id);
            return;
        }

        shadow.Decaying = true;
    }

    /// <summary>
    /// Retires all paths when a replacement move has no local plan identifying its walkers.
    /// </summary>
    public void HoldAll()
    {
        foreach (var shadow in _shadows.Values) shadow.Holding = true;
    }

    /// <summary>
    /// Transitions every active shadow into decay (or drops it if its offset is negligible).
    /// </summary>
    public void CancelAll()
    {
        if (_shadows.Count == 0) return;

        _expired.Clear();
        foreach (var (id, shadow) in _shadows)
        {
            if (shadow.Offset.LengthSquared() < ClearThreshold * ClearThreshold) _expired.Add(id);
            else shadow.Decaying = true;
        }

        foreach (var id in _expired) _shadows.Remove(id);
    }

    /// <summary>
    /// Drops every shadow immediately (on epoch change or world switch).
    /// </summary>
    public void Clear() => _shadows.Clear();

    #endregion

    #region Step and query

    /// <summary>
    /// Advances active lead shadows along their planned waypoints and exponentially decays residual offsets against <paramref name="current"/>.
    /// </summary>
    public void Advance(double realSeconds, double simSpeed, WorldSnapshot previous, WorldSnapshot current, float alpha)
    {
        if (_shadows.Count == 0 || realSeconds <= 0) return;

        _expired.Clear();
        float decay = MathF.Exp(-(float)realSeconds / DecaySeconds);

        foreach (var (id, shadow) in _shadows)
        {
            var c = FindCharacter(current, id);
            if (c is null || !CanWalk(c))
            {
                _expired.Add(id);
                continue;
            }

            if (!shadow.Decaying && !StepLead(shadow, c, realSeconds, simSpeed))
            {
                _expired.Add(id);
                continue;
            }

            if (shadow.Decaying)
            {
                Reconcile(shadow, c, previous, alpha, decay);
                if (shadow.Offset.LengthSquared() < ClearThreshold * ClearThreshold) _expired.Add(id);
            }
        }

        foreach (var id in _expired) _shadows.Remove(id);
    }

    /// <summary>
    /// Returns the current visual offset for <paramref name="id"/>, or <see cref="Vector3.Zero"/> when none is active.
    /// </summary>
    public Vector3 OffsetOf(CharacterId id) => _shadows.TryGetValue(id, out var shadow) ? shadow.Offset : Vector3.Zero;

    /// <summary>
    /// Keeps the correction from overtaking forward motion while the server catches up. A stopped or rejected move still settles with time.
    /// </summary>
    static void Reconcile(Shadow shadow, CharacterSnapshot c, WorldSnapshot previous, float alpha, float decay)
    {
        var before = FindCharacter(previous, c.Id)?.Position ?? c.Position;
        var position = Interp.Lerp(before, c.Position, alpha);
        var step = position - shadow.LastPosition;
        shadow.LastPosition = position;

        float lengthSquared = shadow.Offset.LengthSquared();
        float forward = Vector3.Dot(step, shadow.Offset);
        if (forward > 0) decay = MathF.Max(decay, 1f - forward / lengthSquared);
        else if (step == Vector3.Zero && before != c.Position) return;

        shadow.Offset *= decay;
    }

    /// <summary>
    /// Steps a leading shadow; returns false when it should be dropped immediately (a teleport or jump beyond <see cref="MaxJump"/>).
    /// </summary>
    static bool StepLead(Shadow shadow, CharacterSnapshot c, double realSeconds, double simSpeed)
    {
        if (c.Position != shadow.Start)
        {
            if (Vector3.DistanceSquared(c.Position, shadow.Start) > MaxJump * MaxJump) return false;

            // The renderer already interpolates the server step. Subtracting it here would move the character back.
            shadow.Decaying = true;
            return true;
        }

        shadow.Elapsed += realSeconds;
        if (shadow.Elapsed >= MaxLeadSeconds)
        {
            shadow.Decaying = true;
            return true;
        }

        if (shadow.Holding) return true;

        if (simSpeed > 0)
        {
            float step = MathF.Min((float)(shadow.Speed * realSeconds * simSpeed), MathF.Max(0f, MaxLead - shadow.Travelled));
            AdvanceAlongPath(shadow, step);
        }

        shadow.Offset = shadow.VisualPosition - shadow.Start;
        return true;
    }

    /// <summary>
    /// Moves <paramref name="shadow"/> forward by up to <paramref name="distance"/> world units along its waypoints.
    /// </summary>
    static void AdvanceAlongPath(Shadow shadow, float distance)
    {
        while (distance > 0f && shadow.Waypoint < shadow.Path.Count)
        {
            var target = shadow.Path[shadow.Waypoint];
            var delta = target - shadow.VisualPosition;
            float length = delta.Length();

            if (length <= 1e-4f)
            {
                shadow.Waypoint++;
                continue;
            }

            if (distance >= length)
            {
                shadow.VisualPosition = target;
                shadow.Travelled += length;
                distance -= length;
                shadow.Waypoint++;
            }
            else
            {
                shadow.VisualPosition += delta * (distance / length);
                shadow.Travelled += distance;
                distance = 0f;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="c"/> is alive and standing free on its feet (not down, dead, carried, in bed or getting up).
    /// </summary>
    static bool CanWalk(CharacterSnapshot c) =>
        !c.Down && c.Body is not { Dead: true } && c.CarriedBy.IsNone && !c.InBed
        && c.AnimationIntent?.Has(AnimationIntentFlags.GettingUp) != true;

    /// <summary>
    /// Estimates <paramref name="c"/>'s movement speed in world units per game second from its snapshot fields.
    /// </summary>
    static float EstimateSpeed(CharacterSnapshot c)
    {
        if ((c.Orders & CharacterOrders.Sneak) != 0 && c.Hud?.Skill?.Stealth is { MaxSpeed: > 0 } stealth)
            return stealth.MaxSpeed;

        if (c.Body?.Crawling == true) return 5f;
        if (c.Body?.StayingLow == true) return 7f;
        if (c.RunSpeed == SpeedMode.Walk) return 15f;

        if (c.Hud?.Skill?.Athletics is { TotalSpeed: > 0 } athletics)
            return c.RunSpeed == SpeedMode.Run ? MathF.Min(athletics.TotalSpeed, SpeedMode.RunCap) : athletics.TotalSpeed;

        return 42f;
    }

    /// <summary>
    /// Finds character <paramref name="id"/> in <paramref name="snapshot"/>, or null when absent.
    /// </summary>
    static CharacterSnapshot? FindCharacter(WorldSnapshot snapshot, CharacterId id)
    {
        foreach (var c in snapshot.Characters)
        {
            if (c.Id == id) return c;
        }

        return null;
    }

    #endregion
}
