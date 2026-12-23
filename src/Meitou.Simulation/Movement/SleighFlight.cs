using System.Numerics;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Movement;

/// <summary>
/// A single server-owned carrier. Only the authoritative world steers it. Its held pilot's published pose carries the whole rig to clients.
/// </summary>
internal sealed class SleighFlight
{
    /// <summary>
    /// Pilot's feet above the runners and near-ground vertical speed in world units.
    /// </summary>
    const float Deck = ChristmasState.DeckHeight, Climb = 52;

    /// <summary>
    /// This instance owns only this hold. Another carrier may take over before we dismount.
    /// </summary>
    readonly CharacterHold _hold = new(CarrierId.Of("meitou.christmas", 1));

    /// <summary>
    /// Horizontal waypoints. Altitude is the carrier's, never the clicked ground height.
    /// </summary>
    readonly Queue<Vector2> _route = new();

    /// <summary>
    /// Last safe fallback if there is no walkable surface near the destination.
    /// </summary>
    Vector3 _launch;

    /// <summary>
    /// Forward speed of the vehicle, independent of the pilot's athletics.
    /// </summary>
    float _speed;

    /// <summary>
    /// Smoothed climb angle in radians.
    /// </summary>
    float _pitch;

    /// <summary>
    /// Shared render pose of pilot and team.
    /// </summary>
    internal ModClipPose? Pose { get; private set; }

    /// <summary>
    /// Check ownership before publishing a pose.
    /// </summary>
    internal bool Holds(CharacterCold cold) => cold.ModHold == _hold;

    /// <summary>
    /// Accept only a free, conscious player humanoid. An invalid replacement leaves the previous pilot in place.
    /// </summary>
    internal void Mount(World world, CharacterId id)
    {
        var table = world.Characters;
        if (world.Christmas.Rider == id || !table.TryResolveNext(id, out int slot)) return;
        if (table.Cold(slot) is not { ModHold: null } cold || !Eligible(cold)) return;

        Land(world);
        PlayerOrders.Stop(world, slot, cold);
        _launch = table.Next[slot].Position;
        cold.ModHold = _hold;
        world.Christmas = world.Christmas with { Rider = id, Parts = world.Christmas.Parts | ChristmasState.Sleigh };
    }

    /// <summary>
    /// Release only our attachment and put the pilot down before normal ground steering resumes.
    /// </summary>
    internal void Land(World world)
    {
        if (world.Christmas.Rider is not { } id) return;

        Hover();
        Pose = null;
        _pitch = 0;
        world.Christmas = world.Christmas with { Rider = null };

        var table = world.Characters;
        if (!table.TryResolveKept(id, out int slot) || table.Cold(slot) is not { } cold || cold.ModHold != _hold) return;

        cold.ModHold = null;
        if (!cold.CarriedBy.IsNone || cold.InSomething != Locks.HeldState.None) return;

        ref var pilot = ref table.Next[slot];
        pilot.Position = LandingPoint(world, pilot.Position);
        pilot.Velocity = Vector3.Zero;
    }

    /// <summary>
    /// Shared by dismount and save capture, since the flight itself is transient.
    /// </summary>
    internal Vector3 LandingPoint(World world, Vector3 at)
    {
        if (CharacterPlacement.WalkableNear(world, new(at.X, at.Z), 0) is not { } spot) return _launch;

        return new Vector3(spot.X, world.Walkability.GroundHeight(spot.X, spot.Y), spot.Y);
    }

    /// <summary>
    /// Replace the current route or add a shift-click destination.
    /// </summary>
    internal void Direct(Vector3 target, bool queued)
    {
        if (!float.IsFinite(target.X) || !float.IsFinite(target.Z)) return;

        if (!queued) _route.Clear();
        if (_route.Count < 64) _route.Enqueue(new Vector2(target.X, target.Z));
    }

    /// <summary>
    /// Stop cancels travel without dismissing the mount.
    /// </summary>
    internal void Hover()
    {
        _route.Clear();
        _speed = 0;
    }

    /// <summary>
    /// Move the carrier once after all input systems have consumed their commands, before the held character's movement step.
    /// </summary>
    internal void Advance(World world)
    {
        var table = world.Characters;
        if (world.Christmas.Rider is not { } rider || !table.TryResolveNext(rider, out int slot)
            || table.Cold(slot) is not { } cold || cold.ModHold != _hold || !Eligible(cold))
        {
            Land(world);
            return;
        }

        ref var pilot = ref table.Next[slot];
        float dt = world.TickSeconds;
        var at = pilot.Position;
        var next = new Vector2(at.X, at.Z);
        float ground = world.Walkability.GroundHeight(at.X, at.Z);

        var settings = world.Christmas;
        if (settings.Altitude == 0) Hover();
        else if (settings.SpeedKmh == 0) _speed = 0;
        else if (at.Y >= ground + 8 && _route.TryPeek(out var goal))
            next = Fly(next, goal, ref pilot.Yaw, dt, settings.SpeedKmh / .36f);

        Pose = Place(world, next, pilot.Yaw, at.Y, settings.Altitude * 10, dt);
        pilot.Position = Pose.Value.Position;
        pilot.Velocity = Vector3.Zero;
    }

    /// <summary>
    /// Check the full team length in flight. Blend the rocking motion into the slope under the runners near touchdown.
    /// </summary>
    ModClipPose Place(World world, Vector2 at, float yaw, float previous, float clearance, float dt)
    {
        var (sin, cos) = StrictMathF.SinCos(yaw);
        var forward = new Vector2(sin, cos);
        var right = new Vector2(cos, -sin);

        float Ground(Vector2 point) => world.Walkability.GroundHeight(point.X, point.Y);

        float floor = Ground(at) + Deck;
        float target = floor;
        if (clearance > 0)
        {
            for (int row = 0; row < ChristmasState.Rows; row++)
                target = MathF.Max(target, Ground(at + forward * (ChristmasState.FirstPair + ChristmasState.PairSpacing * row)) + Deck);
        }

        // Accelerate through large height changes, easing back to the original rate near the target and the ground.
        float delta = target + clearance - previous;
        float rate = Math.Clamp(Math.Min(Math.Abs(delta), previous - floor) * .8f, Climb, 550);
        float rise = Math.Clamp(delta, -rate * dt, rate * dt);
        float height = MathF.Max(floor, previous + rise);
        float air = Math.Clamp((height - floor) / 40, 0, 1);
        float slope = StrictMathF.Atan2(Ground(at - forward * 12) - Ground(at + forward * 12), 24);
        float bank = StrictMathF.Atan2(Ground(at + right * 6) - Ground(at - right * 6), 12);

        var (wave, _) = StrictMathF.SinCos((float)(world.Tick * (double)dt % 4) * (MathF.PI / 2));
        _pitch += (-rise / (rate * dt) * .095f - _pitch) * Math.Min(1, dt * 4);
        float pitch = float.Lerp(slope, wave * .052f + _pitch, air);
        var rotation = Quaternion.CreateFromYawPitchRoll(yaw, pitch, bank * (1 - air));

        return new ModClipPose(new Vector3(at.X, height, at.Y), rotation);
    }

    /// <summary>
    /// Turn towards the waypoint with the normal heading limiter. Brake as the distance runs out and snap only the last step.
    /// </summary>
    Vector2 Fly(Vector2 at, Vector2 goal, ref float yaw, float dt, float cruise)
    {
        float acceleration = Math.Max(220, cruise / 2.5f);
        var delta = goal - at;
        float distance = delta.Length();
        if (distance > .1f)
        {
            _speed = MathF.Min(cruise, MathF.Min(_speed + acceleration * dt, MathF.Sqrt(2 * acceleration * distance)));
            var (heading, speed) = MovementSystem.Turn(yaw, delta / distance, _speed, dt, 3.5f);
            yaw = StrictMathF.Atan2(heading.X, heading.Y);
            if (speed * dt < distance) return at + heading * (speed * dt);
        }

        _route.Dequeue();
        _speed = 0;
        return goal;
    }

    /// <summary>
    /// A carried, downed or imprisoned pilot cannot fly.
    /// </summary>
    static bool Eligible(CharacterCold cold) =>
        cold is { IsPlayer: true, Animal: null, DiedTick: < 0, Aboard: null, InSomething: Locks.HeldState.None }
        && cold.Medical is not { Incapacitated: true } && cold.CarriedBy.IsNone;
}
