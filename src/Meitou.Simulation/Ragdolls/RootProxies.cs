using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// What a dedicated server simulates of a whole-body ragdoll (<see cref="ServerScaling.RootProxy"/>; docs/simulation.md "Ragdolls", <b>Engine</b>, not in
/// the original): its root alone, as one body that falls, lands, slides and settles on the terrain, a building's floor or a moving obstacle's deck, wades
/// in water and freezes about when the articulated ragdoll does. The root is what gameplay reads: the character's position and water state follow it
/// as they follow a ragdoll's root, and looting, carrying and first aid work at it. The joints, limbs and the carried bodies' dangling are the replicas'
/// own (docs/replication.md "Ragdolls on a replica").
/// </summary>
sealed class RootProxies
{
    #region State

    /// <summary>
    /// The age (game seconds) a proxy freezes at once it has landed and is still: the articulated ragdoll's freeze (<see cref="RagdollSystem.FreezeEarliest"/>
    /// and the still share of its bodies) came 2.0 to 2.7 s after the fall began, 2.14 s on average (<b>Observed</b>, 56 knockdowns on open ground,
    /// docs/simulation.md "Ragdolls").
    /// </summary>
    const float SettleAge = 2.15f;
    /// <summary>
    /// The share of the flat speed a proxy keeps when it first touches a surface: the articulated ragdoll's limbs and joints take much of the throw
    /// on touchdown, which a single body does not (fitted to the same knockdowns: the mean distance the root went along a throw of 12.5 to 100 units/s).
    /// </summary>
    const float Touchdown = 0.45f;
    /// <summary>
    /// The age a proxy still moving freezes at whatever it does (the articulated ragdoll's freeze window ends 5 s after it opens).
    /// </summary>
    const float LatestSettle = RagdollSystem.FreezeEarliest + 5;
    /// <summary>
    /// A proxy is still under this flat and vertical speed (world units/s).
    /// </summary>
    const float StillSpeed = 3;
    /// <summary>
    /// The share of its fall speed a proxy bounces up with, none below <see cref="BounceFrom"/> (a body settling on the ground does not bounce).
    /// </summary>
    const float Bounce = 0.15f, BounceFrom = 20;
    /// <summary>
    /// The most a step may raise the root over a rise in the ground (units): more is a cliff or a wall, which stops it.
    /// </summary>
    const float MaxClimb = 4;
    /// <summary>
    /// The share of the flat speed a proxy keeps when it runs against a wall, a cliff or a building's side (it rebounds).
    /// </summary>
    const float WallBounce = 0.2f;
    /// <summary>
    /// How far over the root the ray for a building's floor starts at least and how far under it the floor is still found (units): a root in a room
    /// finds its own floor, not the ceiling. The ray of a step that falls farther starts where the root was, so it finds a floor the step passes.
    /// </summary>
    const float FloorRise = 4, FloorReach = 24;
    /// <summary>
    /// How far a deck is found under a falling root (units).
    /// </summary>
    const float DeckReach = 24;
    /// <summary>
    /// The spacing of the samples that give the ground's slope (units), and the slope (rise over run) a proxy lies still on: the articulated bodies'
    /// contact friction is 4 (<see cref="RagdollPhysics.Friction"/>), so they slide only down a slope steeper than about 60 degrees (a proxy that slid
    /// from 0.55, 30 degrees, ended 16 units from the ragdoll that stayed put, <b>Observed</b>).
    /// </summary>
    const float SlopeStep = 3, StaticSlope = 2;
    /// <summary>
    /// The drag of the water on a floating proxy (per second), which settles its bobbing about the surface.
    /// </summary>
    const float WaterDrag = 3;
    /// <summary>
    /// The flat speed of a throw (world units/s) below which the character gets up facing as it did: a blow pushes at 12.5 at least, a fall alone
    /// leaves no heading (<b>Observed</b>: the head of a body that was not thrown lies any way).
    /// </summary>
    const float MinHeading = 12;

    /// <summary>
    /// One whole-body ragdoll's root.
    /// </summary>
    sealed class Proxy
    {
        /// <summary>
        /// The character.
        /// </summary>
        public required CharacterId Id;
        /// <summary>
        /// The root body's centre: the character's position while it is down (<see cref="RagdollDefinition.RootAt"/>).
        /// </summary>
        public Vector3 Root;
        /// <summary>
        /// Its speed (world units/s).
        /// </summary>
        public Vector3 Velocity;
        /// <summary>
        /// How high the root rests over the surface it lies on: the root body's thickness.
        /// </summary>
        public float Rest;
        /// <summary>
        /// The facing the character gets up with (radians, 0 along +Z): the blow's heading, the way the head lay in the articulated ragdolls that were
        /// thrown (<b>Observed</b>); NaN: it keeps its own.
        /// </summary>
        public float Heading = float.NaN;
        /// <summary>
        /// Game seconds since it began falling (half speed in water, as the ragdoll's freeze timer runs).
        /// </summary>
        public float Age;
        /// <summary>
        /// Whether it has touched a surface since it began, and whether the last step left it on one.
        /// </summary>
        public bool Landed, Grounded;
        /// <summary>
        /// Whether the last step began where the terrain does not count: indoors (<see cref="RagdollSystem.IsIndoors"/>) or in a cut interior.
        /// </summary>
        public bool Indoors;
        /// <summary>
        /// Whether it is frozen: at rest where it is, not simulated.
        /// </summary>
        public bool Frozen;
        /// <summary>
        /// Whether it was frozen only because its zone left <see cref="World.ActiveZones"/> (it thaws when the zone loads).
        /// </summary>
        public bool Unloaded;
        /// <summary>
        /// The moving obstacle whose deck it lies on (its scene number; 0: none), and while frozen onto it the root in the obstacle's space.
        /// </summary>
        public int Support;
        /// <summary>
        /// The obstacle a frozen proxy rides (0: none) and where its root is in the obstacle's space.
        /// </summary>
        public int Carrier;
        /// <summary>
        /// The root in <see cref="Carrier"/>'s space while frozen onto it.
        /// </summary>
        public Vector3 Local;
        /// <summary>
        /// The age the current calm spell on a deck began at (<see cref="RagdollSystem.CalmSeconds"/>).
        /// </summary>
        public float CalmSince;
    }

    /// <summary>
    /// The proxies by character.
    /// </summary>
    readonly Dictionary<CharacterId, Proxy> _proxies = [];
    /// <summary>
    /// The proxies' characters in the order they were made (the hash's order).
    /// </summary>
    readonly List<CharacterId> _order = [];
    /// <summary>
    /// Where a new proxy starts (null: the character has no ragdoll definition).
    /// </summary>
    readonly Func<CharacterCold, CharacterHot, ProxyStart?> _start;
    /// <summary>
    /// Real seconds of motion owed since the last step; not saved or hashed.
    /// </summary>
    float _due;

    /// <summary>
    /// The place a new proxy starts at: the root body's centre in the animation's pose, how high it rests, and the definition (a saved pose reads
    /// its root by it).
    /// </summary>
    /// <param name="Root">The root body's centre.</param>
    /// <param name="Rest">How high the root rests over the surface.</param>
    /// <param name="Definition">The character's ragdoll definition.</param>
    public readonly record struct ProxyStart(Vector3 Root, float Rest, RagdollDefinition Definition);

    /// <summary>
    /// Proxies that start from where <paramref name="start"/> puts the root.
    /// </summary>
    public RootProxies(Func<CharacterCold, CharacterHot, ProxyStart?> start) => _start = start;

    /// <summary>
    /// The proxies in play (frozen ones included).
    /// </summary>
    public int Count => _proxies.Count;

    /// <summary>
    /// The proxies still moving.
    /// </summary>
    public int Moving { get; private set; }

    /// <summary>
    /// Whether the character has a whole-body proxy (the ragdoll system's <see cref="IRagdollState.WasWhole"/>).
    /// </summary>
    public bool IsWhole(CharacterId id) => _proxies.ContainsKey(id);

    /// <summary>
    /// Whether the character's proxy is moving: a far character's turn is not skipped while it is (<c>RagdollSystem.Prepare</c>).
    /// </summary>
    public bool IsMoving(CharacterId id) => _proxies.TryGetValue(id, out var p) && !p.Frozen;

    #endregion

    #region Set up

    /// <summary>
    /// Step 1 for one character, serial in slot order: starts, keeps or ends its proxy by the parts it wants. True when the proxy has the character this
    /// tick (it wants a whole body and not a carried one): the caller leaves it alone. False for any other, and a proxy it had is ended, the character
    /// getting up.
    /// </summary>
    public bool SetUp(World world, int slot, RagdollPart wanted, bool advanced)
    {
        var table = world.Characters;
        var id = table.IdOf(slot);
        var cold = table.Cold(slot)!;
        _proxies.TryGetValue(id, out var proxy);

        if ((wanted & RagdollPart.Whole) == 0 || (wanted & RagdollPart.CarryMode) != 0)
        {
            if (proxy is not null) End(world, proxy, ref table.Next[slot], cold, (wanted & RagdollPart.CarryMode) == 0);
            return false;
        }

        if (proxy is null && !RagdollSystem.ZoneLoaded(world, table.Next[slot].Position)) return true;
        if (proxy is null && !Start(world, slot, cold, advanced)) return false;

        Launch(table.Cold(slot)!, id);
        return true;
    }

    /// <summary>
    /// Starts the character's proxy at the root of its animated pose: with the blow that put it down (<see cref="RagdollSystem.BlowOf"/>) or a saved
    /// ragdoll's root and freeze. False when it has no ragdoll definition (it then slides as without a ragdoll). The caller has seen its zone loaded.
    /// </summary>
    bool Start(World world, int slot, CharacterCold cold, bool advanced)
    {
        var table = world.Characters;
        ref var hot = ref table.Next[slot];
        if (_start(cold, hot) is not { } start) return false;

        var blow = RagdollSystem.BlowOf(cold, table.Previous[slot].Velocity, advanced);
        var saved = cold.Save?.Ragdoll;
        cold.Blow = null;
        cold.Strike = null;
        if (cold.Save is not null) cold.Save.Ragdoll = null;

        var proxy = new Proxy { Id = table.IdOf(slot), Root = start.Root, Rest = start.Rest };
        if (saved is not null && RagdollSystem.Fits(start.Definition, saved, hot.Position)) Restore(proxy, start.Definition, saved);
        else Throw(proxy, blow);

        _proxies[proxy.Id] = proxy;
        _order.Add(proxy.Id);
        hot.Position = proxy.Root;
        hot.Velocity = Vector3.Zero;

        return true;
    }

    /// <summary>
    /// Gives a new proxy the speed of the blow (<see cref="RagdollBlow.Velocity"/>; a moving box's, <see cref="RagdollStrike.Hit"/>, on the motion) and
    /// the heading the character will get up facing.
    /// </summary>
    static void Throw(Proxy proxy, RagdollBlow blow)
    {
        var velocity = blow.Velocity;
        if (blow.Strike is { } strike) velocity = strike.Hit(proxy.Root, velocity, proxy.Rest);

        proxy.Velocity = velocity;
        proxy.Heading = HeadingOf(blow.Push == Vector3.Zero ? velocity : blow.Push);
    }

    /// <summary>
    /// The heading (radians, 0 along +Z) of a throw's flat part; NaN when it is slower than <see cref="MinHeading"/>.
    /// </summary>
    static float HeadingOf(Vector3 throwing) =>
        throwing.X * throwing.X + throwing.Z * throwing.Z < MinHeading * MinHeading
            ? float.NaN
            : StrictMathF.Atan2(throwing.X, throwing.Z);

    /// <summary>
    /// Puts a proxy where a saved ragdoll had its root, frozen when the save had it settled; an unsettled one falls on from there.
    /// </summary>
    static void Restore(Proxy proxy, RagdollDefinition definition, Saving.SavedRagdoll saved)
    {
        proxy.Root = definition.RootAt(saved.Pose);
        if (!saved.Frozen || saved.Age < RagdollSystem.FreezeEarliest) return;

        (proxy.Frozen, proxy.Landed, proxy.Age) = (true, true, saved.Age);
    }

    /// <summary>
    /// Takes a debug throw (<see cref="CharacterCold.Launch"/>) given to a character whose proxy is in play: it adds to the speed and wakes a frozen
    /// proxy.
    /// </summary>
    void Launch(CharacterCold cold, CharacterId id)
    {
        if (cold.Launch is not { } launch) return;

        cold.Launch = null;
        var proxy = _proxies[id];
        proxy.Velocity += launch;
        Wake(proxy, resetAge: true);
    }

    /// <summary>
    /// The proxy ends: the character is no longer a whole-body ragdoll. Getting up (not laid in a bed or a cage, not picked up) it stands on the
    /// ground under the root facing the way it was thrown (<see cref="RagdollSystem.StandUp"/>).
    /// </summary>
    void End(World world, Proxy proxy, ref CharacterHot hot, CharacterCold cold, bool gettingUp)
    {
        if (gettingUp && cold.InSomething == Locks.HeldState.None)
        {
            RagdollSystem.StandUp(world, proxy.Root, ref hot);
            if (!float.IsNaN(proxy.Heading)) hot.Yaw = proxy.Heading;
        }

        _proxies.Remove(proxy.Id);
        _order.Remove(proxy.Id);
    }

    #endregion

    #region The step

    /// <summary>
    /// Step 2 and 3 for every proxy: the root moves by the physics step when one is due (the same pacing as the articulated ragdolls, in real time),
    /// settles or freezes, and the character's position and water state follow it. A Slowshift tick is longer than the physics' longest step
    /// (<see cref="RagdollPhysics.MaxStep"/>) and is made of several, so a body falls as fast on a loaded server.
    /// </summary>
    public void Step(World world, IRagdollEnvironment env, float dt, MovingObstacles? obstacles)
    {
        Moving = 0;
        foreach (var id in _order)
            if (!_proxies[id].Frozen) Moving++;

        _due = Moving > 0 ? _due + dt / MathF.Max(1, world.PhysicsSpeed) : 0;
        bool due = Moving > 0 && _due >= RagdollPhysics.StepOf(dt, 1) - 1e-5f;
        float step = _due;
        if (due) _due = 0;

        for (int k = _order.Count - 1; k >= 0; k--)
        {
            var id = _order[k];
            if (world.Characters.TryResolveNext(id, out int slot)) Advance(world, _proxies[id], slot, env, dt, due ? step : 0, obstacles);
            else Remove(k, id);
        }
    }

    /// <summary>
    /// Removes the proxy of <paramref name="id"/> if one exists (serial phases only).
    /// </summary>
    public void Remove(CharacterId id)
    {
        if (!_proxies.Remove(id)) return;

        _order.Remove(id);
    }

    /// <summary>
    /// Takes the proxy of a character that is gone.
    /// </summary>
    void Remove(int index, CharacterId id)
    {
        _proxies.Remove(id);
        _order.RemoveAt(index);
    }

    /// <summary>
    /// One proxy's tick: <paramref name="step"/> seconds of motion (0: none due), then what a frozen or settled one does.
    /// </summary>
    void Advance(World world, Proxy proxy, int slot, IRagdollEnvironment env, float dt, float step, MovingObstacles? obstacles)
    {
        ref var hot = ref world.Characters.Next[slot];
        var cold = world.Characters.Cold(slot)!;
        if (proxy.Frozen)
        {
            WhileFrozen(world, proxy, ref hot, obstacles);
            return;
        }

        bool swims = cold.Race is { Swims: true };
        bool afloat = swims && proxy.Root.Y <= WorldWater.Height;
        proxy.Age += afloat ? dt * 0.5f : dt;

        int parts = (int)MathF.Ceiling(step / RagdollPhysics.MaxStep - 1e-3f);
        for (int k = 0; k < parts && !proxy.Frozen; k++) Integrate(world, proxy, env, step / parts, swims, obstacles);

        if (!RagdollSystem.ZoneLoaded(world, proxy.Root)) Freeze(proxy, obstacles, unloaded: true);
        else if (Settled(proxy, obstacles)) Freeze(proxy, obstacles, unloaded: false);

        Follow(proxy, ref hot, cold, env);
    }

    /// <summary>
    /// The character's place and water state follow the root (<c>RagdollSystem.PosesBack</c>): its position is the root, it has no speed of its own,
    /// and the ground height under it gives the stand height the water state reads.
    /// </summary>
    static void Follow(Proxy proxy, ref CharacterHot hot, CharacterCold cold, IRagdollEnvironment env)
    {
        hot.Position = proxy.Root;
        hot.Velocity = Vector3.Zero;
        if (cold.CarriedBy.IsNone) RagdollSystem.StandOn(cold, env.GroundHeight(proxy.Root.X, proxy.Root.Z, proxy.Root.Y));
    }

    #endregion

    #region Motion

    /// <summary>
    /// Moves the root by <paramref name="dt"/> seconds: gravity, the water's lift when it floats, the walls, then the surface under it. The step is not
    /// taken while the collision under the root is still being read. A root that fell out of a room under the terrain (the room reaches past its
    /// building's floor) is put on the terrain and frozen there. The original does that only to a root more than 200 below the terrain
    /// (<c>FUN_1407d4470</c>); at once is an engine choice: outdoors the terrain is the floor of a point however far under it the point is, and
    /// one put on it and left to move would be back in the room and fall again.
    /// </summary>
    static void Integrate(World world, Proxy proxy, IRagdollEnvironment env, float dt, bool swims, MovingObstacles? obstacles)
    {
        var from = proxy.Root;
        bool indoors = RagdollSystem.IsIndoors(world, from);
        var velocity = Accelerate(proxy, dt, swims);
        var to = Walls(proxy, env, from, from + velocity * dt, ref velocity, indoors);

        var floor = FloorUnder(env, obstacles, from.Y, to, indoors, out bool ready);
        if (!ready) return;

        bool inside = indoors || env.IsInsideCutInterior(from), leaves = proxy.Indoors && !inside, buried = false;
        proxy.Indoors = inside;
        if (floor.Height - (from.Y - proxy.Rest) > MaxClimb)
        {
            (to, velocity) = Blocked(from, to, velocity);
            floor = FloorUnder(env, obstacles, from.Y, to, indoors, out _);
            buried = leaves && floor.Deck == 0 && floor.Height - (from.Y - proxy.Rest) > MaxClimb;
        }

        Land(proxy, ref to, ref velocity, floor, env, dt, indoors);
        (proxy.Root, proxy.Velocity) = (to, velocity);
        if (buried) Freeze(proxy, obstacles, unloaded: false);
    }

    /// <summary>
    /// The speed after <paramref name="dt"/> seconds of gravity, the buoyancy of a root at or under the water level (<c>RagdollSystem.Buoy</c>'s
    /// acceleration, the drag of the water on top) and the speed limit.
    /// </summary>
    static Vector3 Accelerate(Proxy proxy, float dt, bool swims)
    {
        var velocity = proxy.Velocity;
        velocity.Y -= RagdollPhysics.Gravity * dt;
        if (swims && proxy.Root.Y <= WorldWater.Height)
        {
            velocity.Y += dt * (RagdollPhysics.Gravity + StrictMathF.Log(WorldWater.Height - proxy.Root.Y + 1));
            velocity *= StrictMathF.Exp(-WaterDrag * dt);
        }

        float speed = velocity.Length();
        return speed > RagdollPhysics.MaxSpeed ? velocity * (RagdollPhysics.MaxSpeed / speed) : velocity;
    }

    /// <summary>
    /// <paramref name="to"/> pulled back to short of a building's collision on the flat way from <paramref name="from"/> (at the root's height, the
    /// root's reach added), the flat speed rebounding.
    /// </summary>
    static Vector3 Walls(Proxy proxy, IRagdollEnvironment env, Vector3 from, Vector3 to, ref Vector3 velocity, bool indoors)
    {
        var flat = new Vector3(to.X - from.X, 0, to.Z - from.Z);
        float length = flat.Length();
        if (length < 1e-4f) return to;

        var seg = flat * (1 + proxy.Rest / length);
        float hit = Combat.SolidHits.BuildingHit(env, from, seg, out _, includeFeatures: !indoors);
        if (hit < 0 || hit >= 1) return to;

        velocity = new Vector3(-velocity.X * WallBounce, velocity.Y, -velocity.Z * WallBounce);
        return new Vector3(from.X + seg.X * hit * 0.9f, to.Y, from.Z + seg.Z * hit * 0.9f);
    }

    /// <summary>
    /// A move against a rise too steep to climb (a cliff, a wall of terrain): the root stays where it was, the flat speed rebounding.
    /// </summary>
    static (Vector3 To, Vector3 Velocity) Blocked(Vector3 from, Vector3 to, Vector3 velocity) =>
        (new Vector3(from.X, to.Y, from.Z), new Vector3(-velocity.X * WallBounce, velocity.Y, -velocity.Z * WallBounce));

    /// <summary>
    /// Puts the root on the surface when it is at or under it: bounced a little when it came down fast, slowed by the drag of the ground (the
    /// articulated ragdolls' slide, <see cref="RagdollSystem.SlideDrag"/>), pulled down a steep slope and held still on a gentle one.
    /// </summary>
    static void Land(Proxy proxy, ref Vector3 to, ref Vector3 velocity, Floor floor, IRagdollEnvironment env, float dt, bool indoors)
    {
        float rest = floor.Height + proxy.Rest;
        proxy.Grounded = to.Y <= rest + 0.05f;
        proxy.Support = proxy.Grounded ? floor.Deck : 0;
        if (!proxy.Grounded) return;

        if (!proxy.Landed) velocity = new Vector3(velocity.X * Touchdown, velocity.Y, velocity.Z * Touchdown);
        proxy.Landed = true;
        to.Y = rest;
        velocity.Y = velocity.Y < -BounceFrom ? -velocity.Y * Bounce : 0;

        var deck = floor.Deck != 0 ? floor.DeckVelocity : Vector3.Zero;
        var slide = new Vector2(velocity.X - deck.X, velocity.Z - deck.Z);
        slide = Slide(slide, floor.Deck == 0 && !indoors ? SlopeAt(env, to) : Vector2.Zero, dt);
        velocity = new Vector3(deck.X + slide.X, MathF.Max(velocity.Y, deck.Y), deck.Z + slide.Y);
    }

    /// <summary>
    /// The flat speed of a root on a surface after <paramref name="dt"/> seconds: the ground's drag, the pull down a slope (rise over run
    /// <paramref name="slope"/>) and the standstill on a gentle one.
    /// </summary>
    static Vector2 Slide(Vector2 speed, Vector2 slope, float dt)
    {
        speed *= StrictMathF.Exp(-RagdollSystem.SlideDrag * dt);
        if (slope.Length() > StaticSlope) speed -= slope * (RagdollPhysics.Gravity * dt);
        else if (speed.LengthSquared() < StillSpeed * StillSpeed) speed = Vector2.Zero;

        return speed;
    }

    /// <summary>
    /// The terrain's slope under <paramref name="at"/> (rise over run along X and Z).
    /// </summary>
    static Vector2 SlopeAt(IRagdollEnvironment env, Vector3 at)
    {
        float dx = env.GroundHeight(at.X + SlopeStep, at.Z, at.Y) - env.GroundHeight(at.X - SlopeStep, at.Z, at.Y);
        float dz = env.GroundHeight(at.X, at.Z + SlopeStep, at.Y) - env.GroundHeight(at.X, at.Z - SlopeStep, at.Y);

        return new Vector2(dx, dz) / (2 * SlopeStep);
    }

    /// <summary>
    /// The surface under a point: its height, the obstacle whose deck it is (0: ground), and that deck's velocity there.
    /// </summary>
    readonly record struct Floor(float Height, int Deck, Vector3 DeckVelocity);

    /// <summary>
    /// The highest of the terrain, a building's floor within <see cref="FloorReach"/> under <paramref name="at"/> and a moving obstacle's deck
    /// (<see cref="MovingObstacles.DeckUnder"/>), the root having come from the height <paramref name="fromY"/>; a height of negative infinity when
    /// there is none, which leaves the root falling. <paramref name="ready"/> false while a building's collision under it is still being read.
    /// </summary>
    static Floor FloorUnder(IRagdollEnvironment env, MovingObstacles? obstacles, float fromY, Vector3 at, bool indoors, out bool ready)
    {
        float rise = MathF.Max(FloorRise, fromY - at.Y);
        var top = at + new Vector3(0, rise, 0);
        float hit = Combat.SolidHits.BuildingHit(env, top, new Vector3(0, -(rise + FloorReach), 0), out ready, includeFeatures: !indoors);
        float height = hit >= 0 ? top.Y - hit * (rise + FloorReach) : float.NegativeInfinity;

        // The terrain never counts indoors (group 4) or in a cut interior, also while the building's floor is still out of the ray's reach: it can
        // run through the room far over that floor (the Ash Dome's), where a body left on it is out of everyone's reach.
        if (!indoors)
        {
            float terrain = env.GroundHeight(at.X, at.Z, at.Y);
            if (terrain > height && !env.IsInsideCutInterior(at)) height = terrain;
        }

        var floor = new Floor(height, 0, Vector3.Zero);
        if (obstacles is not null && obstacles.DeckUnder(at, DeckReach, out int owner, out float deck) && deck > floor.Height)
            floor = new Floor(deck, owner, obstacles.VelocityAt(owner, new Vector3(at.X, deck, at.Z)));

        return floor;
    }

    #endregion

    #region Settling

    /// <summary>
    /// Whether the proxy freezes now: it has landed and is still once it is <see cref="SettleAge"/> old (a body in the air at its top is not still),
    /// whatever it does at <see cref="LatestSettle"/>; one on a moving obstacle's deck by the deck's rule (<see cref="SettlesOnDeck"/>).
    /// </summary>
    static bool Settled(Proxy proxy, MovingObstacles? obstacles)
    {
        if (proxy.Age < SettleAge) return false;
        if (proxy.Support != 0 && obstacles is not null) return SettlesOnDeck(proxy, obstacles);
        if (proxy.Age >= LatestSettle && proxy.Landed || proxy.Age >= RagdollSystem.MidAirLimit) return true;

        return proxy.Grounded && proxy.Velocity.LengthSquared() < StillSpeed * StillSpeed * 4;
    }

    /// <summary>
    /// A proxy on a moving obstacle settles once the obstacle has been calm (<see cref="RagdollSystem.Calm"/>) for
    /// <see cref="RagdollSystem.CalmSeconds"/> and the proxy is still against the deck under it.
    /// </summary>
    static bool SettlesOnDeck(Proxy proxy, MovingObstacles obstacles)
    {
        if (obstacles.UnrestOf(proxy.Support) is not { } unrest || !RagdollSystem.Calm(unrest))
        {
            proxy.CalmSince = proxy.Age;
            return false;
        }

        var relative = proxy.Velocity - obstacles.VelocityAt(proxy.Support, proxy.Root);
        return proxy.Age - proxy.CalmSince >= RagdollSystem.CalmSeconds && relative.LengthSquared() < StillSpeed * StillSpeed * 4;
    }

    /// <summary>
    /// Freezes the proxy where it is (<paramref name="unloaded"/>: its zone is not loaded, it thaws when it is), onto the obstacle it lies on.
    /// </summary>
    static void Freeze(Proxy proxy, MovingObstacles? obstacles, bool unloaded)
    {
        proxy.Frozen = true;
        proxy.Unloaded = unloaded;
        proxy.Velocity = Vector3.Zero;
        proxy.Carrier = 0;
        if (unloaded || proxy.Support == 0 || obstacles?.PoseOf(proxy.Support) is not { } pose) return;

        proxy.Carrier = proxy.Support;
        proxy.Local = Vector3.Transform(proxy.Root - pose.Position, Quaternion.Conjugate(pose.Orientation));
    }

    /// <summary>
    /// A frozen proxy: one that waited for its zone thaws once it loads; one frozen onto an obstacle rides it (<see cref="Ride"/>); any other wakes
    /// when a moving obstacle presses into it.
    /// </summary>
    void WhileFrozen(World world, Proxy proxy, ref CharacterHot hot, MovingObstacles? obstacles)
    {
        if (proxy.Unloaded)
        {
            if (RagdollSystem.ZoneLoaded(world, proxy.Root)) Wake(proxy, resetAge: true);
        }
        else if (proxy.Carrier != 0 && obstacles is not null) Ride(proxy, ref hot, obstacles);
        else if (obstacles is { Count: > 0 } && obstacles.Touches(proxy.Root, movingOnly: true)) Wake(proxy, resetAge: false);
    }

    /// <summary>
    /// A proxy frozen onto an obstacle put where the obstacle has it now; woken, with the obstacle's motion there, when the obstacle is gone or shakes it
    /// loose (<see cref="Shaken"/>).
    /// </summary>
    void Ride(Proxy proxy, ref CharacterHot hot, MovingObstacles obstacles)
    {
        if (obstacles.PoseOf(proxy.Carrier) is not { } pose || obstacles.UnrestOf(proxy.Carrier) is not { } unrest || Shaken(proxy, unrest, obstacles))
        {
            var motion = obstacles.VelocityAt(proxy.Carrier, proxy.Root);
            Wake(proxy, resetAge: false);
            proxy.Velocity = motion;
            return;
        }

        proxy.Root = pose.Position + Vector3.Transform(proxy.Local, pose.Orientation);
        hot.Position = proxy.Root;
        hot.Velocity = Vector3.Zero;
    }

    /// <summary>
    /// Whether the obstacle shakes a proxy frozen on it loose: a jolt past <see cref="RagdollSystem.WakeJolt"/>, a tilt past
    /// <see cref="RagdollSystem.SlideDegrees"/>, or its ramp moving under the root.
    /// </summary>
    static bool Shaken(Proxy proxy, MovingObstacles.Unrest unrest, MovingObstacles obstacles) =>
        unrest.Jolt > RagdollSystem.WakeJolt || unrest.UpY < StrictMathF.Cos(RagdollSystem.SlideDegrees * MathF.PI / 180)
        || unrest.Shifting && obstacles.Touches(-proxy.Carrier, proxy.Root);

    /// <summary>
    /// Wakes a frozen proxy where it lies to fall, slide or ride on; with <paramref name="resetAge"/> its settling starts again.
    /// </summary>
    static void Wake(Proxy proxy, bool resetAge)
    {
        proxy.Frozen = false;
        proxy.Unloaded = false;
        proxy.Carrier = 0;
        proxy.CalmSince = 0;
        if (resetAge) (proxy.Age, proxy.Landed) = (0, false);
    }

    #endregion

    #region Hash and debug

    /// <summary>
    /// Adds the proxies to the world's state hash, in the order they were made.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        if (_proxies.Count == 0) return;

        hasher.Add(0x52507879);
        foreach (var id in _order)
        {
            var proxy = _proxies[id];
            hasher.Add(id);
            hasher.Add(proxy.Frozen);
            hasher.Add(proxy.Age);
            hasher.Add(proxy.Root);
            hasher.Add(proxy.Velocity);
        }
    }

    /// <summary>
    /// A line for the console's <c>ragdoll-dump</c>: the proxy's state; null without one.
    /// </summary>
    public string? Describe(CharacterId id) =>
        _proxies.TryGetValue(id, out var p)
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"mask Whole proxy frozen {p.Frozen} carrier {p.Carrier} age {p.Age:0.00} root=({p.Root.X:0.00},{p.Root.Y:0.00},{p.Root.Z:0.00})")
            : null;

    #endregion
}
