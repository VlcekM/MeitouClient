using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A replica's own animation blending (<see cref="ServerScaling.AnimationProxy"/>): a dedicated server runs only the lightweight animation proxy and
/// publishes compact <see cref="AnimationIntent"/> values, so each replica drives multi-layer blending locally using <see cref="AnimationSystem"/>
/// and fills <see cref="CharacterSnapshot.Animations"/> on the snapshot the renderer and audio read.
/// </summary>
public sealed class ReplicaAnimations
{
    #region Setup

    /// <summary>
    /// The most ticks one frame advances per character (matches <see cref="ReplicaRagdolls"/>).
    /// </summary>
    const int MaxTicks = 12;

    /// <summary>
    /// Squared XZ speed above which a displacement between frames is treated as a teleport rather than walking velocity.
    /// </summary>
    const float MaxSpeedSq = 500 * 500;

    /// <summary>
    /// Shared animation system whose <see cref="AnimationSystem.StepRemote"/> and <see cref="AnimationSystem.Publish"/> drive every shadow.
    /// </summary>
    readonly AnimationSystem _animations;

    /// <summary>
    /// Shadow animation state per character id.
    /// </summary>
    readonly Dictionary<CharacterId, Shadow> _shadows = [];

    /// <summary>
    /// The tick of the last frame taken (-1: none).
    /// </summary>
    long _tick = -1;

    /// <summary>
    /// The frame stamp: shadows with another stamp after a frame are removed.
    /// </summary>
    int _stamp;

    /// <summary>
    /// Per-character shadow state kept across frames.
    /// </summary>
    sealed class Shadow
    {
        /// <summary>
        /// The character's local multi-layer animation state.
        /// </summary>
        public readonly CharacterAnimation Animation = new();

        /// <summary>
        /// Lightweight cold state reused by <see cref="AnimationSystem.StepRemote"/>.
        /// </summary>
        public readonly CharacterCold Cold = new();

        /// <summary>
        /// Scratch layer list filled by <see cref="AnimationSystem.Publish"/>.
        /// </summary>
        public readonly List<AnimationLayer> Layers = [];

        /// <summary>
        /// Last seen world position for velocity estimation.
        /// </summary>
        public Vector3 LastPosition;

        /// <summary>
        /// Whether <see cref="LastPosition"/> has been set.
        /// </summary>
        public bool HasPosition;

        /// <summary>
        /// The <see cref="_stamp"/> of the last frame this character appeared in.
        /// </summary>
        public int Seen;
    }

    /// <summary>
    /// Creates a replica animation driver for <paramref name="library"/>, <paramref name="lengths"/> and <paramref name="rigs"/> with blend rate
    /// <paramref name="blendRate"/>.
    /// </summary>
    public ReplicaAnimations(AnimationLibrary library, AnimationLengths lengths, CharacterRigs? rigs, float blendRate = 4) =>
        _animations = new AnimationSystem(library, lengths, blendRate) { Rigs = rigs };

    /// <summary>
    /// Number of characters currently tracked with local shadow animation state.
    /// </summary>
    public int Count => _shadows.Count;

    /// <summary>
    /// Forgets every shadow (a new world or session epoch).
    /// </summary>
    public void Reset()
    {
        _shadows.Clear();
        _tick = -1;
    }

    #endregion

    #region Frame

    /// <summary>
    /// Advances local shadow animations to <paramref name="current"/>'s tick for every character that carries an
    /// <see cref="CharacterSnapshot.AnimationIntent"/> and no server-published layers, returning a snapshot with
    /// <see cref="CharacterSnapshot.Animations"/> populated (or <paramref name="current"/> unchanged when no character needs it).
    /// </summary>
    public WorldSnapshot Take(WorldSnapshot current, WorldSnapshot previous) => Take(current, previous, static _ => null);

    /// <summary>
    /// <see cref="Take(WorldSnapshot, WorldSnapshot)"/> with the velocity a character is drawn moving at from <paramref name="drawn"/> (units per game
    /// second), so its legs match the picture where that is not the server's own steps; null there: measured from the two frames.
    /// </summary>
    public WorldSnapshot Take(WorldSnapshot current, WorldSnapshot previous, Func<CharacterId, Vector3?> drawn)
    {
        if (current.Tick < _tick) Reset();

        _stamp++;
        int ticks = _tick < 0 ? 1 : (int)Math.Clamp(current.Tick - _tick, 0, MaxTicks);
        _tick = current.Tick;

        float tickSeconds = current.Clock.TickSeconds;
        var characters = current.Characters;
        CharacterSnapshot[]? shown = null;
        Dictionary<CharacterId, CharacterSnapshot>? before = null;

        for (int i = 0; i < characters.Count; i++)
        {
            var c = characters[i];
            if (c.AnimationIntent is not { } intent || c.Animations.Count > 0) continue;

            if (!_shadows.TryGetValue(c.Id, out var shadow))
            {
                shadow = new Shadow();
                _shadows[c.Id] = shadow;
            }

            shadow.Seen = _stamp;
            before ??= previous.Characters.ToDictionary(static p => p.Id);
            var prevChar = before.GetValueOrDefault(c.Id);
            var velocity = drawn(c.Id) ?? VelocityOf(shadow, c, prevChar, ticks * tickSeconds);
            StepShadow(shadow, c, velocity, intent, current, ticks, tickSeconds);

            shown ??= [.. characters];
            var copy = shown[i].Copy();
            copy.Animations = shadow.Layers.Count == 0 ? [] : [.. shadow.Layers];
            shown[i] = copy;
        }

        RemoveUnused();
        return shown is null ? current : current with { Characters = shown };
    }

    /// <summary>
    /// Steps one character's shadow animation, moving at <paramref name="velocity"/>, and refreshes its published layer list.
    /// </summary>
    void StepShadow(Shadow shadow, CharacterSnapshot c, Vector3 velocity, AnimationIntent intent, WorldSnapshot current, int ticks,
        float tickSeconds)
    {
        var a = shadow.Animation;
        int steps = ticks > 0 ? ticks : a.Count == 0 ? 1 : 0;
        if (steps > 0)
        {
            bool inCombat = c.InCombat && !intent.Has(AnimationIntentFlags.Approaching);
            bool held = current.Rules.Christmas.Aboard(c.Id) || !c.HeldBy.IsNone || c.DrawnPose is not null || intent.HeldClip >= 0;
            for (int k = 0; k < steps; k++)
            {
                long stepTick = current.Tick - steps + 1 + k;
                float speed = held
                    ? a.SeatedSpeed()
                    : SpeedFor(a, velocity, c.Yaw, inCombat, intent.Has(AnimationIntentFlags.Strafing), tickSeconds);
                _animations.StepRemote(a, shadow.Cold, c, intent, speed, tickSeconds, current.Rules.Seed, Rng.Key(c.Id), stepTick,
                    current.Rules.PrisonPoseFix, current.Rules.CagedAnimalFix);
            }

            _animations.Publish(a, shadow.Layers);
        }

        shadow.LastPosition = c.Position;
        shadow.HasPosition = true;
    }

    /// <summary>
    /// Estimates world velocity from <paramref name="prevChar"/> or <paramref name="shadow"/>'s last position over <paramref name="totalDt"/>
    /// seconds, returning zero on first sight, pause, or teleport.
    /// </summary>
    static Vector3 VelocityOf(Shadow shadow, CharacterSnapshot c, CharacterSnapshot? prevChar, float totalDt)
    {
        if (totalDt <= 0) return Vector3.Zero;

        Vector3 from;
        if (prevChar is not null) from = prevChar.Position;
        else if (shadow.HasPosition) from = shadow.LastPosition;
        else return Vector3.Zero;

        var delta = c.Position - from;
        var v = delta / totalDt;
        return v.X * v.X + v.Z * v.Z > MaxSpeedSq ? Vector3.Zero : v;
    }

    /// <summary>
    /// Computes the smoothed speed (signed along facing with strafe speed in combat) for one remote step.
    /// </summary>
    static float SpeedFor(CharacterAnimation a, Vector3 velocity, float yaw, bool inCombat, bool strafing, float dt)
    {
        float speed;
        if (inCombat)
        {
            float sin = StrictMathF.Sin(yaw), cos = StrictMathF.Cos(yaw);
            float forward = velocity.X * sin + velocity.Z * cos;
            float side = velocity.Z * sin - velocity.X * cos;
            a.Strafing = strafing;
            if (MathF.Abs(forward) > 1 && MathF.Abs(side) < 0.5f) side = 0;
            a.StrafeSpeed = strafing ? side : 0;
            speed = forward;
        }
        else
        {
            (a.Strafing, a.StrafeTimer, a.StrafeSpeed, a.StrafeShare) = (false, 0, 0, 0);
            speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
        }

        return a.SmoothSpeed(speed, CharacterAnimation.WindowFor(dt));
    }

    /// <summary>
    /// Removes shadows of characters no longer present in the current frame or no longer using the animation proxy.
    /// </summary>
    void RemoveUnused()
    {
        List<CharacterId>? gone = null;
        foreach (var (id, shadow) in _shadows)
            if (shadow.Seen != _stamp) (gone ??= []).Add(id);

        if (gone is null) return;

        foreach (var id in gone) _shadows.Remove(id);
    }

    #endregion
}
