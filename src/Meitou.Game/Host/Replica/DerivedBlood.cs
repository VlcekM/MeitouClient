using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The blood a replica leaves on the ground itself (docs/game/blood-decals.md, docs/replication.md "Derived effects"): the pools, smears and drops
/// of a bleeding character, from the bleeding its snapshot publishes (<see cref="BodyStatus.Bleeding"/>) and how it moved, and the splash of a hit.
/// The rules and sizes are the simulation's (<c>BodySystem.BloodTrail</c>, <c>CombatSystem.Splash</c>); the dice are the replica's own, as the marks
/// are display only.
/// </summary>
sealed class DerivedBlood(Action<WorldEvent> emit, DerivedRaces races)
{
    #region Trail

    /// <summary>
    /// The most pool marks made for one character in one frame (a frame is a few ticks; a long gap does not flood).
    /// </summary>
    const int MaxPoolsPerFrame = 8;

    /// <summary>
    /// A smear is made once the character is this far (squared) from the last place it left blood (<c>BodySystem.BloodTrail</c>: 4 units).
    /// </summary>
    const float SmearDistanceSquared = 16;

    /// <summary>
    /// A drop is made only where the character is more than this far from the last place it left blood.
    /// </summary>
    const float DripDistanceSquared = 1;

    /// <summary>
    /// The displacement per tick under which a character stands still (the simulation's velocity is exactly 0 then).
    /// </summary>
    const float StillSpeed = 0.01f;

    /// <summary>
    /// The replica's dice.
    /// </summary>
    readonly Random _random = new();

    /// <summary>
    /// A bleeding character's marks for the step to this frame. One that is down or low grows its pool while still (the carrier's speed decides when
    /// it is carried) and leaves a smear along its way every 4 units; one upright or carried along leaves drops.
    /// </summary>
    public void Trail(CharacterSnapshot c, SeenCharacter seen, in FrameStep step, Vector2 carrierVelocity, bool carried)
    {
        float bleeding = c.Body?.Bleeding ?? 0;
        if (bleeding <= 0 || c.Appearance is not { } look) return;

        uint colour = races.Of(look).BloodColour;
        var velocity = carried ? carrierVelocity : seen.Velocity;
        bool still = velocity.LengthSquared() < StillSpeed * StillSpeed || !carried && (seen.Staggering || c.Body is { Unconscious: true } or { Dead: true });
        bool low = c.Body is { Unconscious: true } or { Dead: true } or { Crawling: true } or { StayingLow: true } or { PlayingDead: true };
        if (low && still) Pools(c, seen, step, bleeding, colour);
        else if (low && !carried) Smear(c, seen, step, velocity, bleeding, colour);
        else if (bleeding > 0.01f) Drip(c, seen, step, bleeding, colour);
    }

    /// <summary>
    /// A character lying still: one pool mark for each tick of the step, as the simulation makes one a tick.
    /// </summary>
    void Pools(CharacterSnapshot c, SeenCharacter seen, in FrameStep step, float bleeding, uint colour)
    {
        for (int tick = 0; tick < Math.Min(step.Ticks, MaxPoolsPerFrame); tick++)
            emit(Mark(step, new BloodMark(BloodMarkKind.Pool, c.Id, c.Position, default, bleeding, colour)));

        seen.BloodAt = c.Position;
    }

    /// <summary>
    /// A character crawling on: a smear along its way, as opaque as it bleeds, once it is 4 units from the last place.
    /// </summary>
    void Smear(CharacterSnapshot c, SeenCharacter seen, in FrameStep step, Vector2 velocity, float bleeding, uint colour)
    {
        if (HorizontalSquared(c.Position, seen.BloodAt) <= SmearDistanceSquared) return;

        seen.BloodAt = c.Position;
        emit(Mark(step, new BloodMark(BloodMarkKind.Smear, c.Id, c.Position, velocity, Math.Clamp(bleeding, 0, 1), colour)));
    }

    /// <summary>
    /// A character upright or carried along: a build-up of random x bleeding x time x 10 that makes a drop once past 1, where it has moved more than
    /// a unit.
    /// </summary>
    void Drip(CharacterSnapshot c, SeenCharacter seen, in FrameStep step, float bleeding, uint colour)
    {
        seen.BloodDrip += _random.NextSingle() * bleeding * step.Seconds * 10;
        if (seen.BloodDrip <= 1) return;

        seen.BloodDrip = 0;
        if (HorizontalSquared(c.Position, seen.BloodAt) <= DripDistanceSquared) return;

        seen.BloodAt = c.Position;
        var around = new Vector2(_random.NextSingle() - 0.5f, _random.NextSingle() - 0.5f);
        emit(Mark(step, new BloodMark(BloodMarkKind.Drip, c.Id, c.Position, around, MathF.Min(bleeding * 0.1f, 0.5f), colour)));
    }

    /// <summary>
    /// The squared distance of two places on the ground.
    /// </summary>
    static float HorizontalSquared(Vector3 a, Vector3 b) => Vector2.DistanceSquared(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// The event of a mark made in this step.
    /// </summary>
    static BloodWorldEvent Mark(in FrameStep step, in BloodMark mark) => new(step.Tick, in mark);

    #endregion

    #region Splash

    /// <summary>
    /// The size of a splash of a light hit and of a heavy one: the simulation's is the damage over 100 between 0.05 and 0.5, which the replica does not
    /// know; a heavy blow is the one that staggers past the threshold, so it gets the larger (engine choice).
    /// </summary>
    const float LightSplash = 0.2f, HeavySplash = 0.4f;

    /// <summary>
    /// How far a splash flies at most, and how far its direction is turned either way (<c>CombatSystem.Splash</c>: 20 units, 50 degrees).
    /// </summary>
    const float SplashReach = 20, SplashTurn = 50 * MathF.PI / 180;

    /// <summary>
    /// The splash a hit leaves: flung from the victim away from the attacker, turned by up to 50 degrees either way, up to 20 units far; none for a
    /// race that does not bleed. <paramref name="weaponOf"/>: the attacker whose weapon takes some of the blood (null: fists).
    /// </summary>
    public void Splash(CharacterSnapshot victim, Vector3 from, bool heavy, CharacterId? weaponOf, in FrameStep step)
    {
        if (victim.Appearance is not { } look || victim.Body is null || !races.Of(look).Bleeds) return;

        var away = new Vector2(victim.Position.X - from.X, victim.Position.Z - from.Z);
        away = away.LengthSquared() < 1e-6f ? new Vector2(MathF.Sin(victim.Yaw), MathF.Cos(victim.Yaw)) : Vector2.Normalize(away);
        float turn = (_random.NextSingle() * 2 - 1) * SplashTurn;
        var (s, cos) = MathF.SinCos(turn);
        var direction = new Vector2(away.X * cos + away.Y * s, away.Y * cos - away.X * s);
        float far = _random.NextSingle() * SplashReach;
        var at = victim.Position + new Vector3(direction.X, 0, direction.Y) * far;
        emit(Mark(step, new BloodMark(BloodMarkKind.Splash, victim.Id, at, direction, heavy ? HeavySplash : LightSplash,
            races.Of(look).BloodColour, Attacker: weaponOf)));
    }

    #endregion
}
