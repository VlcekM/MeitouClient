using System.Numerics;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Movement;

/// <summary>
/// A single server-owned carrier. Only the authoritative world steers it. Its held pilot's published pose carries the whole rig to clients.
/// </summary>
internal sealed class SleighFlight
{
    #region Flight state

    /// <summary>
    /// Chair animation root above the runners and near-ground vertical speed in world units.
    /// </summary>
    const float Deck = ChristmasState.DeckHeight, Climb = 52;

    /// <summary>
    /// This instance owns only this hold. Another carrier may take over before we dismount.
    /// </summary>
    readonly CharacterHold _hold = new(CarrierId.Of("meitou.christmas", 1)) { Seated = true };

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
    /// Heading shared by all seats across pilot changes.
    /// </summary>
    float _yaw;

    /// <summary>
    /// Deck centre in flight or at rest.
    /// </summary>
    ModClipPose? _pose;

    /// <summary>
    /// Only the admin who boarded the pilot may route it through ordinary move orders.
    /// </summary>
    readonly Dictionary<CharacterId, int> _drivers = [];

    #endregion

    #region Boarding and release

    /// <summary>
    /// Only spawn replaces the sleigh. A boarding request fills one free seat on the existing vehicle.
    /// </summary>
    internal void Mount(World world, CharacterId id, int seat, bool spawn)
    {
        var table = world.Characters;
        var state = world.Christmas;
        if (!spawn && (_pose is null || !state.CanEmbark())) return;
        if (state.Aboard(id) || !table.TryResolveNext(id, out int slot)) return;
        if (table.Cold(slot) is not { ModHold: null } cold || !Eligible(cold)) return;

        if (spawn)
        {
            Land(world);
            _launch = table.Next[slot].Position;
            _yaw = table.Next[slot].Yaw;
            _pose = new ModClipPose(_launch, Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw));
        }

        PlayerOrders.Stop(world, slot, cold);
        cold.ModHold = _hold;
        _drivers[id] = seat;
        state = world.Christmas;
        world.Christmas = state.Rider is null
            ? state with { Rider = id, Parked = null }
            : state with { Passengers = [.. state.Passengers, id] };
    }

    /// <summary>
    /// Transfer only the actual shoulder occupant. Check every condition before releasing the carry links.
    /// A transferred passenger never receives a driver entry, even when the carrier and passenger share a faction.
    /// </summary>
    internal void LoadPassenger(World world, CharacterId carrier, CharacterId id)
    {
        var table = world.Characters;
        var state = world.Christmas;
        if (_pose is null || !state.HasPassengerSpace() || state.Aboard(id) || carrier == id) return;
        if (!table.TryResolveNext(carrier, out int from) || table.Cold(from)?.Carrying != id) return;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { ModHold: null } cold) return;
        if (cold.CarriedBy != carrier || !CanSit(cold)) return;

        if (world.SystemOf<Carrying.CarrySystem>()?.LetGo(world, from) != true) return;

        PlayerOrders.Stop(world, slot, cold);
        cold.ModHold = _hold;
        world.Christmas = state with { Passengers = [id] };
    }

    /// <summary>
    /// Despawning clears every seat, including an empty parked sleigh.
    /// </summary>
    internal void Land(World world)
    {
        foreach (var passenger in world.Christmas.Passengers) Release(world, passenger);
        if (world.Christmas.Rider is { } id) Release(world, id);

        Hover();
        _pose = null;
        _pitch = 0;
        world.Christmas = world.Christmas with { Rider = null, Passengers = [], Parked = null };
    }

    /// <summary>
    /// Hand over only to an admin-boarded rider. With no driver the sleigh parks below, keeping a transferred passenger aboard.
    /// </summary>
    internal void Disembark(World world, CharacterId id)
    {
        var state = world.Christmas;
        if (!state.Aboard(id)) return;

        Release(world, id);
        if (id != state.Rider)
        {
            world.Christmas = state with { Passengers = state.Passengers.Where(p => p != id).ToArray() };
            return;
        }

        if (state.Passengers.Count > 0 && _drivers.ContainsKey(state.Passengers[0]))
        {
            world.Christmas = state with { Rider = state.Passengers[0], Passengers = [] };
            return;
        }

        Hover();
        _pitch = 0;
        if (_pose is { } deck)
            _pose = Place(world, new(deck.Position.X, deck.Position.Z), deck.Position, 0, parked: true);

        world.Christmas = state with { Rider = null, Parked = _pose, Altitude = 0 };
    }

    /// <summary>
    /// Put a free rider beside the runners, leaving any replacement hold intact.
    /// </summary>
    void Release(World world, CharacterId id)
    {
        _drivers.Remove(id);
        var table = world.Characters;
        if (!table.TryResolveKept(id, out int slot) || table.Cold(slot) is not { } cold || cold.ModHold != _hold) return;

        cold.ModHold = null;
        cold.ModClip = null;
        if (!cold.CarriedBy.IsNone || cold.InSomething != Locks.HeldState.None) return;

        ref var rider = ref table.Next[slot];
        var exit = rider.Position;
        if (_pose is { } deck)
        {
            float side = world.Christmas.Passengers.FirstOrDefault() == id ? -1 : 1;
            exit = deck.Position + Vector3.Transform(new Vector3(side * 18, 0, id == world.Christmas.Rider ? 0 : -10), deck.Rotation);
        }

        rider.Position = LandingPoint(world, exit);
        rider.Velocity = Vector3.Zero;
    }

    /// <summary>
    /// Shared by dismount and save capture, since the flight itself is transient.
    /// </summary>
    internal Vector3 LandingPoint(World world, Vector3 at)
    {
        if (CharacterPlacement.WalkableNear(world, new(at.X, at.Z), 0) is not { } spot) return _launch;

        return new Vector3(spot.X, world.Walkability.GroundHeight(spot.X, spot.Y), spot.Y);
    }

    #endregion

    #region Flight and rider poses

    /// <summary>
    /// Replace the current route or add a shift-click destination.
    /// </summary>
    internal void Direct(CharacterId rider, int seat, Vector3 target, bool queued)
    {
        if (!_drivers.TryGetValue(rider, out int driver) || driver != seat) return;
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
        foreach (var passenger in world.Christmas.Passengers)
            if (!Ready(world, passenger)) Disembark(world, passenger);

        if (world.Christmas.Rider is { } pilot && !Ready(world, pilot)) Disembark(world, pilot);
        if (_pose is not { } deck) return;
        if (world.Christmas.Rider is not { } rider)
        {
            if (world.Christmas.Passengers.Count > 0) Sit(world, world.Christmas.Passengers[0], deck, -ChristmasState.SeatOffset);
            return;
        }

        float dt = world.TickSeconds;
        var at = deck.Position;
        var next = new Vector2(at.X, at.Z);
        float ground = world.Walkability.GroundHeight(at.X, at.Z);

        var settings = world.Christmas;
        if (settings.Altitude == 0) Hover();
        else if (settings.SpeedKmh == 0) _speed = 0;
        else if (at.Y >= ground + 8 && _route.TryPeek(out var goal))
            next = Fly(next, goal, ref _yaw, dt, settings.SpeedKmh / .36f);

        deck = Place(world, next, at, settings.Altitude * 10);
        _pose = deck;
        float offset = settings.PilotOffset();
        Sit(world, rider, deck, offset);
        if (settings.Passengers.Count > 0) Sit(world, settings.Passengers[0], deck, -offset);
    }

    /// <summary>
    /// The character may have died, disappeared or been claimed by another carrier.
    /// </summary>
    bool Ready(World world, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold || cold.ModHold != _hold) return false;

        return _drivers.ContainsKey(id) ? Eligible(cold) : CanSit(cold) && cold.CarriedBy.IsNone;
    }

    /// <summary>
    /// Each rider plays the installed chair clip with the deck's bank and pitch.
    /// </summary>
    void Sit(World world, CharacterId id, ModClipPose deck, float offset)
    {
        ref var rider = ref world.Characters.Next[id.Slot];
        rider.Position = deck.Position + Vector3.Transform(Vector3.UnitX * offset, deck.Rotation);
        rider.Yaw = _yaw;
        rider.Velocity = Vector3.Zero;
        world.Characters.Cold(id.Slot)!.ModClip = new ModClip("sitting chair", world.Tick) { Drawn = new(rider.Position, deck.Rotation) };
    }

    /// <summary>
    /// Check the full team length in flight. Blend the rocking motion into the slope under the runners near touchdown.
    /// </summary>
    ModClipPose Place(World world, Vector2 at, Vector3 previous, float clearance, bool parked = false)
    {
        float dt = world.TickSeconds;
        var (sin, cos) = StrictMathF.SinCos(_yaw);
        var forward = new Vector2(sin, cos);
        var right = new Vector2(cos, -sin);

        float Ground(Vector2 point) => world.Walkability.GroundHeight(point.X, point.Y);

        float floor = Ground(at) + Deck;
        float height = parked ? floor : FlightHeight(world, at, forward, right, previous, floor, clearance);
        float rise = Math.Clamp((height - previous.Y) / (Climb * dt), -1, 1);

        float air = Math.Clamp((height - floor) / 40, 0, 1);
        float slope = StrictMathF.Atan2(Ground(at - forward * 12) - Ground(at + forward * 12), 24);
        float bank = StrictMathF.Atan2(Ground(at + right * 6) - Ground(at - right * 6), 12);

        var (wave, _) = StrictMathF.SinCos((float)(world.Tick * (double)dt % 4) * (MathF.PI / 2));
        if (!parked) _pitch += (-rise * .095f - _pitch) * Math.Min(1, dt * 4);
        float pitch = float.Lerp(slope, wave * .052f + _pitch, air);
        var rotation = Quaternion.CreateFromYawPitchRoll(_yaw, pitch, bank * (1 - air));

        return new ModClipPose(new Vector3(at.X, height, at.Y), rotation);
    }

    /// <summary>
    /// Keep the normal easing for landing and altitude changes. In motion, reserve up to four metres above the whole team.
    /// </summary>
    float FlightHeight(World world, Vector2 at, Vector2 forward, Vector2 right, Vector3 previous, float floor, float clearance)
    {
        float dt = world.TickSeconds;
        float travel = Vector2.Distance(at, new(previous.X, previous.Z));
        float minimum = floor;
        float target = floor + clearance;
        float climb = 0;
        if (clearance > 0)
        {
            const float nose = ChristmasState.FirstPair + ChristmasState.PairSpacing * (ChristmasState.Rows - 1) + 8;
            float highest = floor;
            for (float d = -16; d <= nose; d += 8)
                highest = Math.Max(highest, CrossSection(world, at + forward * d, right));

            target = highest + clearance;
            if (travel > 0)
            {
                // Build the safety margin gradually during takeoff.
                float altitude = previous.Y - world.Walkability.GroundHeight(previous.X, previous.Z) - Deck;
                float margin = Math.Clamp(altitude, 0, Math.Min(40, clearance));
                minimum = highest + margin;
                if (_route.TryPeek(out var goal))
                {
                    float reach = Math.Min(travel * .5f / dt, Vector2.Distance(goal, at));
                    climb = ApproachClimb(world, at + forward * nose, forward, right, previous.Y - margin, travel, reach);
                }
            }
        }

        float delta = target - previous.Y;
        float rate = Math.Clamp(Math.Min(Math.Abs(delta), previous.Y - floor) * .8f, Climb, 550);
        float rise = Math.Clamp(delta, -rate * dt, rate * dt);
        if (climb > 0) rise = Math.Max(rise, climb);

        return Math.Max(minimum, previous.Y + rise);
    }

    /// <summary>
    /// Look half a second ahead along the actual heading, stopping at the waypoint. Divide each shortfall by the ticks left to clear it.
    /// </summary>
    static float ApproachClimb(World world, Vector2 nose, Vector2 forward, Vector2 right, float bottom, float travel, float reach)
    {
        float rise = 0;
        for (float d = 8; d <= reach; d += 8)
        {
            float gap = CrossSection(world, nose + forward * d, right) - bottom;
            rise = Math.Max(rise, gap / Math.Max(1, d / travel));
        }

        return rise;
    }

    /// <summary>
    /// Ground under the centre line and both columns of the team, measured at the seat root.
    /// </summary>
    static float CrossSection(World world, Vector2 at, Vector2 right)
    {
        var surface = world.Walkability;
        float Ground(Vector2 p) => Math.Max(surface.TerrainHeight(p.X, p.Y), surface.GroundHeight(p.X, p.Y));

        var side = right * ChristmasState.PairOffset;

        return Math.Max(Ground(at), Math.Max(Ground(at - side), Ground(at + side))) + Deck;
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
    /// The chair fits living humanoids, including unconscious passengers and members of other factions.
    /// </summary>
    static bool CanSit(CharacterCold cold) =>
        cold is { Animal: null, DiedTick: < 0, Aboard: null, InSomething: Locks.HeldState.None } && cold.Carrying.IsNone;

    /// <summary>
    /// Only a conscious, free player character can board independently and take over as pilot.
    /// </summary>
    static bool Eligible(CharacterCold cold) =>
        CanSit(cold) && cold.IsPlayer && cold.Medical is not { Incapacitated: true } && cold.CarriedBy.IsNone;

    #endregion
}
