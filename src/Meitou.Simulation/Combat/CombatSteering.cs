using System.Numerics;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Combat;

/// <summary>
/// A fighter's fight steering (docs/game/combat.md "Fight steering"): the band its fight state asks for (set by the <see cref="PursuitSystem"/> every
/// tick, as the original's states call <c>combatMovementOffensive</c>), the last check that it may steer at its target, and the velocity smoothing.
/// Derived state: not saved; hashed while in use.
/// </summary>
public sealed class SteerState
{
    /// <summary>
    /// Steering this tick (else the fighter walks paths or stands), at the target in <see cref="Target"/>.
    /// </summary>
    public bool Active;
    /// <summary>
    /// The slot it steers at (-1: none).
    /// </summary>
    public int Target = -1;

    /// <summary>
    /// Whom it faces (the original's look-at hand, <c>FUN_1402ae2e0</c>; -1: none, it faces <see cref="Target"/>): set by the attack start and the
    /// swing (its target), the defence update (the swing it follows, not during a rear block) and state 5 (its target); nothing clears it, so the
    /// waiting state 6 keeps the last one.
    /// </summary>
    public int Face = -1;

    /// <summary>
    /// The band of the centre distance beyond the two radii it keeps (min and max of <see cref="CombatSteering.Band"/>), the speed limit, and
    /// <c>powerThrough</c>.
    /// </summary>
    public float Min = 10, Max = 20, Limit = 200;
    /// <summary>
    /// The fight state's <c>powerThrough</c>: the crowd's push is turned to the side of its facing (<see cref="CombatSteering"/>).
    /// </summary>
    public bool PowerThrough;

    /// <summary>
    /// The room for its own body that comes off both ends of every band (+0x110), set as a fight starts (<see cref="Begin"/>; 0 before its first).
    /// </summary>
    public float Margin;

    /// <summary>
    /// How many seconds of a fleeing target's way it seeks ahead of it (0: not leading; <see cref="PursuitSystem"/>, <c>FUN_1404354d0</c>).
    /// </summary>
    public float LeadSeconds;

    /// <summary>
    /// On Block (<see cref="Orders.Defending"/>): it neither walks in nor backs off, and half the crowd's push is left (the flag
    /// <c>FUN_14065ffa0</c> passes to <c>FUN_1402af1e0</c>, <b>Verified</b>).
    /// </summary>
    public bool NoSeek;

    /// <summary>
    /// The tick of the next same-place and clear-line check, and its answer.
    /// </summary>
    public long LineTick;
    /// <summary>
    /// Whether the last check found the line to the target clear.
    /// </summary>
    public bool LineClear;
    /// <summary>
    /// The target slot and generation that <see cref="LineClear"/> was checked against.
    /// </summary>
    public int LineTarget = -1;
    /// <summary>
    /// The target generation matching <see cref="LineTarget"/>.
    /// </summary>
    public int LineGeneration;

    /// <summary>
    /// The target of the path chase the fighter is on (-1: none) and the tick it may end at the earliest: a blocked line met at a new pick or in the
    /// footwork keeps it on its path for <see cref="PursuitSystem.PathChaseSeconds"/> even when the line clears (<c>FUN_14060c8b0</c>,
    /// <c>FUN_14060d6a0</c>). Hashed while chasing.
    /// </summary>
    public int ChaseTarget = -1;
    /// <summary>
    /// The tick the path chase may end at the earliest.
    /// </summary>
    public long PathUntil;

    /// <summary>
    /// The smoothing's last samples, newest first (<see cref="CombatSteering.FilterLength"/>).
    /// </summary>
    internal readonly float[] HistX = new float[CombatSteering.FilterLength], HistZ = new float[CombatSteering.FilterLength];

    /// <summary>
    /// Adds the steering state to <paramref name="h"/>: the band, the line check, the smoothing's samples and, while chasing, the chase.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(0x53746572);
        h.Add(Active);
        h.Add(Target);
        h.Add(Face);
        h.Add(Min);
        h.Add(Max);
        h.Add(Limit);
        h.Add(PowerThrough);
        h.Add(Margin);
        if (LeadSeconds != 0) h.Add(LeadSeconds);
        if (NoSeek) h.Add(NoSeek);
        h.Add(LineTick);
        h.Add(LineClear);
        for (int k = 0; k < CombatSteering.FilterLength; k++)
        {
            h.Add(HistX[k]);
            h.Add(HistZ[k]);
        }
    }

    /// <summary>
    /// A fight starts (<c>initCombatMode</c> <c>FUN_1406659b0</c> mode 0, <c>FUN_1402ae6d0</c>, <b>Verified</b>): <see cref="Margin"/> is copied
    /// from the fight object (+0x278). That one starts at <see cref="CombatSteering.FirstMargin"/> x the footprint, without the size (the constructor,
    /// <c>FUN_14060a9e0</c>), and is <see cref="CombatSteering.LaterMargin"/> x the footprint x the size once a fight has run
    /// (<c>FUN_14060ce30</c>), so an animal below full size keeps nearer to its target in its first fight than in the later ones.
    /// </summary>
    internal void Begin(CharacterCold cold) =>
        Margin = Margin > 0 ? CombatSteering.LaterMargin * CombatSteering.Radius(cold) : CombatSteering.FirstMargin * CombatTuning.Footprint(cold);

    /// <summary>
    /// Back to a standing start: the smoothing forgets (engine choice: the original's filters keep what they had from its last fight).
    /// </summary>
    internal void Reset()
    {
        Array.Clear(HistX);
        Array.Clear(HistZ);
    }
}

/// <summary>
/// The original's fight steering (<c>CombatMovementController::combatMovementUpdate</c>, <b>Observed</b>, docs/game/combat.md "Fight steering"): a
/// velocity built from forces each tick, a seek along the facing to keep the band, repulsion from the bodies round it (enemies and, twice as strong,
/// the rest), a dead zone, the side-step snap, the footwork speed caps and a smoothing filter; after a fleeing target it seeks the lead point at a
/// run. Other running fighters (gap over 90) and those with no clear line to the target walk paths instead (<see cref="PursuitSystem"/>).
/// </summary>
public static class CombatSteering
{
    /// <summary>
    /// The share of the repulsion kept (TOTALREPULSION_DAMPING) and of the off-axis part of the velocity (STRAFE_STATE_DAMPING).
    /// </summary>
    public const float RepulsionDamping = 0.105f, StrafeDamping = 0.105f;

    /// <summary>
    /// The weight of the non-enemies' repulsion against the enemies'.
    /// </summary>
    public const float AllyWeight = 2;

    /// <summary>
    /// The most bodies one repulsion sum takes, enemies and the rest together (engine choice: the nearest, docs/game/combat.md "Fight steering").
    /// </summary>
    public const int MaxRepulsions = 26;

    /// <summary>
    /// How near (centre to centre, 3D) a target must come for a fighter on Hold to walk in to it, unless the player picked it (<b>Verified</b> literal
    /// 40, <c>FUN_14065ffa0</c>, <c>DAT_141685344</c>). Which enemies it may take as its target at all is <c>Orders.HoldPost</c>'s wider test.
    /// </summary>
    public const float HoldWalkIn = 40;

    /// <summary>
    /// The share of the crowd's push left without a seek (<b>Verified</b>, <c>FUN_1402af1e0</c>; <see cref="SteerState.NoSeek"/>).
    /// </summary>
    public const float NoSeekPush = 0.5f;

    /// <summary>
    /// How far beyond the two radii from the lead point the fleeing target's own push on its chaser reaches (<b>Verified</b> literal 40,
    /// <c>FUN_1402af1e0</c>; <see cref="PassPush"/>).
    /// </summary>
    public const float PassReach = 40;

    /// <summary>
    /// The fleeing target's push on its chaser: its scale and the share of the seek its length is held to (<b>Verified</b> literals 3 and 0.8,
    /// <c>FUN_1402af1e0</c>; <see cref="PassPush"/>).
    /// </summary>
    public const float PassPushScale = 3, PassSeekShare = 0.8f;

    /// <summary>
    /// The nearest bodies the repulsion first gathers by distance alone, so a few out of the flocking list among them still leave it its 26 (engine
    /// choice).
    /// </summary>
    const int Gathered = 32;

    /// <summary>
    /// The radius the gathering looks in first (engine choice: in a crowd the nearest 32 stand within it; <see cref="Nearest"/>).
    /// </summary>
    const float NearFirst = 20;

    /// <summary>
    /// The flocking list's reach beyond the two radii and its height limit (<c>FUN_14085a070</c>).
    /// </summary>
    public const float FlockReach = 40, FlockHeight = 20;

    /// <summary>
    /// Speed caps in the footwork: sideways, backing off, and in all (not running).
    /// </summary>
    public const float SideSpeed = 18, BackSpeed = 16, FootworkCap = 18;

    /// <summary>
    /// The smoothing: samples and the weight ratio per 60 fps frame (<c>MotionFilter</c>, 10 and 0.8).
    /// </summary>
    public const int FilterLength = 10;
    /// <summary>
    /// The weight ratio between one smoothing sample and the next, per 60 fps frame (<see cref="FilterLength"/>).
    /// </summary>
    public const float FilterDecay = 0.8f;

    /// <summary>
    /// The room for its own body a fighter's bands leave out, in footprints, in its first fight and in the later ones (<see cref="SteerState.Begin"/>;
    /// <b>Verified</b> literals 1.4 at <c>0x14169bb48</c> and 1.5 at <c>0x1416b3be0</c>).
    /// </summary>
    public const float FirstMargin = 1.4f, LaterMargin = 1.5f;

    /// <summary>
    /// The band from a state's near and far (<c>combatMovementOffensive</c>): with m the margin (<see cref="SteerState.Margin"/>),
    /// min = clamp(near - m, 1, far'), max = max(far', min + 5), far' = clamp(far - m, 0, 9999).
    /// </summary>
    internal static (float Min, float Max) BandWithin(float near, float far, float margin)
    {
        float f = Math.Clamp(far - margin, 0, 9999);
        float min = MathF.Max(MathF.Min(near - margin, f), 1);
        return (min, MathF.Max(f, min + 5));
    }

    /// <summary>
    /// The band of a fighter with steering radius <paramref name="radius"/> (<see cref="Radius"/>) in its later fights (<see cref="LaterMargin"/>).
    /// </summary>
    public static (float Min, float Max) Band(float near, float far, float radius) => BandWithin(near, far, LaterMargin * radius);

    /// <summary>
    /// Left out of the flocking list (<c>FUN_14085a070</c>, docs/game/combat.md "Attack slots and circling"): down, in a cage or a bed, or sitting on
    /// a chair or throne (<c>isSitting</c>; Meitou: resting on a seat). Engine reading: a carried body too.
    /// </summary>
    internal static bool OutOfFlock(in CharacterHot h, CharacterCold c) =>
        c.Medical is { Incapacitated: true } || c.IsImprisoned || c.InSomething == Locks.HeldState.Bed
        || !c.CarriedBy.IsNone || h.Task == (byte)CharacterTask.Rest && c.Ai?.SitClip is not null;

    /// <summary>
    /// A character's steering radius (<c>getRadius</c>): its footprint x its size. Also its nav agent's radius (<c>+0x70</c>), which its path
    /// requests and the wall sweep use (docs/game/pathfinding.md "Walls").
    /// </summary>
    public static float Radius(CharacterCold? c) => CombatTuning.Footprint(c) * (c?.Medical?.ScaleK ?? 1);

    /// <summary>
    /// The fighter's own draws (<c>setupCombatMovementVariables</c>): ENEMY_DIST 15 + 30u, ALLY_DIST the margin of
    /// its running fight (<see cref="SteerState.Margin"/>) + 30u, and the dead zone's STOP and START.
    /// </summary>
    public static (float Enemy, float Ally, float Stop, float Start) Draws(ulong seed, ulong key, CharacterCold cold)
    {
        float margin = cold.Steer is { Margin: > 0 } steer ? steer.Margin : FirstMargin * CombatTuning.Footprint(cold);
        float U(ulong k) => CombatRolls.Float(seed, key, CombatRoll.Steering, k);
        float stop = 3 + 3 * U(2), start = 30 + 3 * stop + 12 * U(3);
        if (cold.Fighter is { IsAnimal: false } f)
        {
            float e = 1 - f.EncumbranceFactor;
            stop = e * 2 * stop + 1;
            start = e * 3 * start + 1;
        }
        stop = Math.Clamp(stop, 0, 20);
        start = MathF.Max(MathF.Min(start, 90), stop + 10);
        return (15 + 30 * U(0), margin + 30 * U(1), stop, start);
    }

    /// <summary>
    /// The slots of the nearest bodies (<see cref="Gathered"/> at most), kept on the stack.
    /// </summary>
    [System.Runtime.CompilerServices.InlineArray(Gathered)]
    struct NearSlots
    {
        /// <summary>
        /// One slot.
        /// </summary>
        int _slot;
    }

    /// <summary>
    /// The squared distances of the nearest bodies, parallel to <see cref="NearSlots"/>.
    /// </summary>
    [System.Runtime.CompilerServices.InlineArray(Gathered)]
    struct NearDistances
    {
        /// <summary>
        /// One squared distance.
        /// </summary>
        float _distance;
    }

    /// <summary>
    /// The state of one fighter's crowd push: who it is, its reaches and facing, and the nearest bodies the grid query gathered.
    /// </summary>
    struct Push
    {
        /// <summary>
        /// The world the bodies are read from.
        /// </summary>
        public World World;
        /// <summary>
        /// The combat system, for the enemy test.
        /// </summary>
        public CombatSystem Combat;
        /// <summary>
        /// The fighter's slot, its target's (never gathered) and its faction.
        /// </summary>
        public int Me, Target, Faction;
        /// <summary>
        /// The fighter's position.
        /// </summary>
        public Vector3 At;
        /// <summary>
        /// The fighter's steering radius, its own footprint radius, the push reach of an enemy and of an ally, and the gathering's reach now.
        /// </summary>
        public float Radius, Own, EnemyReach, AllyReach, Reach;
        /// <summary>
        /// The fighter's facing (X/Z), the side a <c>powerThrough</c> push is turned to.
        /// </summary>
        public Vector2 Face;
        /// <summary>
        /// Whether the push is turned to the side of the facing (<see cref="SteerState.PowerThrough"/>).
        /// </summary>
        public bool Turn;

        /// <summary>
        /// On the second pass only bodies that push go in, after the ones the first pass already tested.
        /// </summary>
        public bool Pushers;
        /// <summary>
        /// Last body tested on the first pass: squared distance and slot. On each retry the slot becomes -1 once its tie has been visited.
        /// </summary>
        public (float DistanceSquared, int Slot) SkipThrough;

        /// <summary>
        /// The nearest bodies so far, by squared distance, ascending (ties: the first seen first); <see cref="Overflow"/> once one was left out.
        /// </summary>
        public NearSlots Slots;
        /// <summary>
        /// The squared distances parallel to <see cref="Slots"/>.
        /// </summary>
        public NearDistances Distances;
        /// <summary>
        /// How many bodies are gathered, and how many may be.
        /// </summary>
        public int Count, Capacity;
        /// <summary>
        /// Whether a body was left out (the list was full and it was not nearer).
        /// </summary>
        public bool Overflow;

        /// <summary>
        /// Puts body <paramref name="c"/> at <paramref name="distance"/> (squared) into the sorted list, dropping the farthest when it is full.
        /// </summary>
        public void Add(int c, float distance)
        {
            if (Count == Capacity && distance >= Distances[Count - 1])
            {
                Overflow = true;
                return;
            }

            // The grid visits ties in the same order at every radius. Keep ties after the last body of the first pass.
            if (Pushers)
            {
                if (distance < SkipThrough.DistanceSquared) return;
                if (distance == SkipThrough.DistanceSquared && SkipThrough.Slot >= 0)
                {
                    if (c == SkipThrough.Slot) SkipThrough.Slot = -1;
                    return;
                }

                if (!Repulsion(in this, c, out _, out _)) return;
            }

            if (Count == Capacity)
            {
                Overflow = true;
                Count--;
            }
            int k = Count++;
            for (; k > 0 && Distances[k - 1] > distance; k--)
            {
                Slots[k] = Slots[k - 1];
                Distances[k] = Distances[k - 1];
            }
            Slots[k] = c;
            Distances[k] = distance;
        }
    }

    /// <summary>
    /// The push of body <paramref name="c"/> on the fighter (<c>getRepulsionVector</c>), false when it is out of the flocking list or too far to
    /// push.
    /// </summary>
    static bool Repulsion(in Push p, int c, out Vector2 v, out bool enemy)
    {
        (v, enemy) = (Vector2.Zero, false);
        var table = p.World.Characters;
        ref readonly var o = ref table.Previous[c];
        if (table.Cold(c) is not { } oc || OutOfFlock(o, oc)) return false;
        float rc = Radius(oc);
        var away = new Vector2(p.At.X - o.Position.X, p.At.Z - o.Position.Z);
        float flatDistance = away.Length();
        if (flatDistance >= p.Own + rc + FlockReach) return false;   // not in the flocking list
        enemy = p.Combat.IsEnemyOf(p.World, c, oc, p.Me, p.Faction);
        float d = Vector3.Distance(o.Position, p.At);
        float magnitude = (1 - d / (rc + (enemy ? p.EnemyReach : p.AllyReach))) * 100;
        if (!(magnitude > 0) || flatDistance < 1e-4f) return false;
        v = away / flatDistance * magnitude;

        // powerThrough: the push is turned to the side of the facing it is on, its length kept (FUN_1402e9530).
        if (p.Turn)
        {
            var side = new Vector2(p.Face.Y, -p.Face.X);
            v = (Vector2.Dot(side, v) > 0 ? side : -side) * magnitude;
        }
        return true;
    }

    /// <summary>
    /// Adds body <paramref name="c"/>'s push to the enemies' or the allies' sum; 1 when it pushes, else 0.
    /// </summary>
    static int Add(in Push p, int c, ref Vector2 enemies, ref Vector2 allies)
    {
        if (!Repulsion(in p, c, out var v, out bool enemy)) return 0;
        if (enemy) enemies += v;
        else allies += v;
        return 1;
    }

    /// <summary>
    /// The grid query's visit: keeps body <paramref name="c"/> when it is alive, not the fighter or its target, within <see cref="FlockHeight"/> and
    /// the reach (and, in the pushers' pass, pushes).
    /// </summary>
    static void Gather(int c, ref Push p)
    {
        if (c == p.Me || c == p.Target) return;
        ref readonly var o = ref p.World.Characters.Previous[c];
        if (!o.Alive || MathF.Abs(o.Position.Y - p.At.Y) >= FlockHeight) return;
        float dx = o.Position.X - p.At.X, dz = o.Position.Z - p.At.Z;
        if (dx * dx + dz * dz >= p.Reach * p.Reach) return;
        p.Add(c, Vector3.DistanceSquared(o.Position, p.At));
    }

    /// <summary>
    /// The nearest bodies <see cref="Gather"/> takes within <paramref name="reach"/> of <paramref name="me"/>. Double the circle until it holds
    /// <see cref="Push.Capacity"/> of them nearer than its radius (none outside it is nearer), or reaches the full extent. A second pass starts
    /// at the radius the first one reached, so it sees the whole prefix to skip.
    /// </summary>
    static void Nearest(World world, Vector3 me, float reach, ref Push q)
    {
        int lastTie = q.SkipThrough.Slot;
        for (float r = q.Reach; ; r *= 2)
        {
            (q.Count, q.Overflow, q.Reach) = (0, false, MathF.Min(r, reach));
            q.SkipThrough.Slot = lastTie;

            // Gather turns away anyone not nearer than the reach on the ground plane before it changes anything, so the grid may pass over
            // those beyond it.
            world.Grid.QueryWithin(me.X, me.Z, q.Reach, ref q, Gather);
            if (!(r < reach)) break;
            if (q.Count == q.Capacity && q.Distances[q.Capacity - 1] < r * r)
            {
                q.Overflow = true;
                break;
            }
        }
    }

    /// <summary>
    /// The steering velocity of fighter <paramref name="i"/> this tick (units per second, X and Z), with <paramref name="face"/> the flat unit vector
    /// to whom it faces (<see cref="SteerState.Face"/>, else its band target; the velocity's own way while it leads a fleeing target); zero when the
    /// band target is gone. The seek and the power-through cone go along the line to the band target (its lead point while leading, or its
    /// out-of-combat <see cref="CombatTuning.Aim"/> point when receding), the side-step snap and the speed caps along the facing (<c>FUN_1402af1e0</c>
    /// overwrites its direction with the look-at's after the forces).
    /// <paramref name="strafing"/> is its side-stepping state (the animation's, last tick); <paramref name="moving"/> whether it moved last tick (the
    /// dead zone's STOP or START). Reads the last tick's places only; partition-safe (writes the fighter's own smoothing and steering speed).
    /// </summary>
    public static Vector2 Velocity(World world, CombatSystem combat, int i, CharacterCold cold, SteerState s, float maxSpeed, bool strafing,
        bool moving, out Vector2 face)
    {
        face = Vector2.Zero;
        var prev = world.Characters.Previous;
        int t = s.Target;
        if ((uint)t >= (uint)prev.Length || !prev[t].Alive) return Vector2.Zero;

        RampSpeed(cold, MathF.Min(s.Limit, maxSpeed), world.TickSeconds);

        // After a fleeing target it seeks the lead point instead of the target (FUN_1402ae0e0 -> FUN_1404354d0).
        bool leading = s.LeadSeconds > 0;
        var me = prev[i].Position;
        var tc = world.Characters.Cold(t);
        var to = SeekPoint(world, i, s, cold, tc, leading, out bool aimedAhead);

        var flat = new Vector2(to.X - me.X, to.Z - me.Z);
        if (flat.LengthSquared() < 1e-6f) return Vector2.Zero;

        var line = Vector2.Normalize(flat);
        face = leading ? line : Facing(prev, i, s, line, aimedAhead);
        float mult = cold.Race?.CombatMoveSpeedMult ?? 1;
        float radius = Radius(cold);
        float rs = radius + Radius(tc);
        float d = Vector3.Distance(me, to);

        // Prone/crawling steering (0x14066036a -> 0x1402aefe0, Verified): direct minimal seek without standing repulsions or side-step snap.
        if (cold.Medical is { Prone: true })
        {
            float crawl = Seek(s, d, rs, mult, leading);
            if (crawl <= 0) return Vector2.Zero;

            return line * MathF.Min(crawl * mult, maxSpeed);
        }

        var (enemyDist, allyDist, stop, start) = Draws(world.Seed, Rng.Key(world.Characters.IdOf(i)), cold);
        var vel = Repulsions(world, combat, i, cold, s, me, rs, radius, line, (enemyDist, allyDist));
        if (s.NoSeek)
        {
            vel *= NoSeekPush;
        }
        else
        {
            float seek = Seek(s, d, rs, mult, leading);
            vel += leading ? line * seek + PassPush(prev[t], me, rs, d, seek, mult) : line * seek;
        }

        // Block or Hold beyond 40 halves steering velocity (0x1406603ef / 0x1402af8f8, Verified).
        if (Orders.Has(cold, CharacterOrders.Block) || Orders.Holding(cold) && d > HoldWalkIn) vel *= 0.5f;

        // The dead zone: under STOP while moving, under START while standing, it stands.
        if (!s.PowerThrough && vel.Length() < (moving ? stop : start)) vel = Vector2.Zero;

        // Leading, it faces the way it moves, so the side-step snap leaves the velocity as it is.
        if (leading && vel.LengthSquared() > 1e-8f) face = Vector2.Normalize(vel);
        else vel = Snap(vel, face, strafing);

        vel = Cap(vel, face, s, cold, maxSpeed);
        vel = new Vector2(Filter(s.HistX, vel.X, world.SteeringFilter), Filter(s.HistZ, vel.Y, world.SteeringFilter));
        return vel * mult;
    }

    /// <summary>
    /// The point fighter <paramref name="i"/> seeks: the lead point while <paramref name="leading"/> (<see cref="LeadPoint"/>), else its band
    /// target's place, or that target's <see cref="CombatTuning.Aim"/> point when it is not in combat footwork and that point is farther away
    /// (<paramref name="aimedAhead"/>; engine rule, docs/game/combat.md "Fight steering": <c>StartAttack</c> measures reach to that point, so a
    /// fighter seeking the target itself paced just outside reach behind a crawling or limping enemy, #2678).
    /// </summary>
    static Vector3 SeekPoint(World world, int i, SteerState s, CharacterCold cold, CharacterCold? tc, bool leading, out bool aimedAhead)
    {
        aimedAhead = false;
        if (leading) return LeadPoint(world, i, s, cold);

        var prev = world.Characters.Previous;
        var target = prev[s.Target].Position;
        if (CombatSystem.InFootwork(tc)) return target;

        var me = prev[i].Position;
        var aim = CombatTuning.Aim(target, prev[s.Target].Velocity, inCombat: false);
        if (Vector3.DistanceSquared(me, aim) <= Vector3.DistanceSquared(me, target)) return target;

        aimedAhead = true;
        return aim;
    }

    /// <summary>
    /// The point a chaser leading its fleeing target seeks: the target's place + its velocity x <see cref="SteerState.LeadSeconds"/>
    /// (<c>FUN_1404354d0</c>). Engine rule: bodies are solid here (the original's chaser runs through its runner), so while it is behind the runner
    /// the point is put <see cref="CombatTuning.PassWidth"/> x the two footprints beside the runner's track, on the chaser's side (by slot when dead
    /// behind), for it to pass the runner rather than push it along.
    /// </summary>
    static Vector3 LeadPoint(World world, int i, SteerState s, CharacterCold cold)
    {
        ref readonly var target = ref world.Characters.Previous[s.Target];
        var me = world.Characters.Previous[i].Position;
        var lead = target.Position + target.Velocity * s.LeadSeconds;
        var heading = new Vector2(target.Velocity.X, target.Velocity.Z);
        var back = new Vector2(me.X - target.Position.X, me.Z - target.Position.Z);
        if (heading.LengthSquared() < 1e-8f || Vector2.Dot(back, heading) >= 0) return lead;

        var across = Vector2.Normalize(new Vector2(-heading.Y, heading.X));
        float side = Vector2.Dot(across, back);
        float pass = CombatTuning.PassWidth * (CombatTuning.Footprint(cold) + CombatTuning.Footprint(world.Characters.Cold(s.Target)));
        var offset = across * (side > 0 || side == 0 && (i & 1) == 0 ? pass : -pass);

        return lead + new Vector3(offset.X, 0, offset.Y);
    }

    /// <summary>
    /// The seek along the line, for a centre distance <paramref name="d"/> and radii <paramref name="rs"/>: walk in beyond max, back off inside min,
    /// else stand; while leading the max end's term alone, so it also backs off inside max, and never the min end's (<c>FUN_1402e93c0</c>).
    /// </summary>
    static float Seek(SteerState s, float d, float rs, float mult, bool leading)
    {
        float outer = (d / (rs + s.Max) - 1) * 100 * 2 * mult;
        if (leading || d > rs + s.Max) return outer;

        return MathF.Min((d / (rs + s.Min) - 1) * 100, 0);
    }

    /// <summary>
    /// The bodies' push round the fighter (<c>FlockingTools::calculateCurrentRepulsionVector</c>), damped: enemies once, the rest twice;
    /// <paramref name="dist"/> its drawn ENEMY_DIST and ALLY_DIST.
    /// </summary>
    static Vector2 Repulsions(World world, CombatSystem combat, int i, CharacterCold cold, SteerState s, Vector3 me, float rs, float radius,
        Vector2 line, (float Enemy, float Ally) dist)
    {
        var q = new Push
        {
            World = world,
            Combat = combat,
            Me = i,
            Target = s.Target,
            Faction = cold.Faction,
            At = me,
            Radius = rs,
            Own = radius,
            Face = line,
            Turn = s.PowerThrough,
            EnemyReach = rs + dist.Enemy,
            AllyReach = rs + dist.Ally,
            Reach = NearFirst,
            Capacity = Gathered,
        };

        // The repulsion takes the nearest MaxRepulsions bodies that push (they push hardest). A body pushes only within both the flocking list's
        // reach and its own reach, so nothing farther than the nearer of the two (plus a large body's radius) is looked at. First the nearest by
        // distance alone, the flocking list's tests only for those.
        float reach = MathF.Min(radius + FlockReach, MathF.Max(q.EnemyReach, q.AllyReach)) + CombatTuning.DefaultFootprint * 4;
        Nearest(world, me, reach, ref q);
        Vector2 enemies = Vector2.Zero, allies = Vector2.Zero;
        int pushes = 0;
        for (int k = 0; k < q.Count && pushes < MaxRepulsions; k++)
            pushes += Add(in q, q.Slots[k], ref enemies, ref allies);

        // Too few push (e.g. a crowd of the fallen). Keep both sums and append only the missing contributions in the same order.
        if (pushes < MaxRepulsions && q.Overflow)
        {
            CheckGather(q.Count == Gathered, "Overflow without a full first pass.");
            q.SkipThrough = (q.Distances[q.Count - 1], q.Slots[q.Count - 1]);
            (q.Capacity, q.Pushers) = (MaxRepulsions - pushes, true);
            Nearest(world, me, reach, ref q);
            CheckGather(pushes + q.Count <= MaxRepulsions, "Too many repulsion contributors.");
            for (int k = 0; k < q.Count; k++) Add(in q, q.Slots[k], ref enemies, ref allies);
        }

        return (enemies + allies * AllyWeight) * RepulsionDamping;
    }

    /// <summary>
    /// A broken shortlist would change which bodies push a fighter.
    /// </summary>
    static void CheckGather(bool valid, string reason)
    {
        if (!valid) Environment.FailFast(reason);
    }

    /// <summary>
    /// The fleeing target's own push on a chaser that leads it (<c>FUN_1402af1e0</c>, <b>Verified</b> by disassembly; constants read from the
    /// binary): <c>getRepulsionVector</c> away from the target with the radii + <see cref="PassReach"/> and the distance to the lead point
    /// (<paramref name="toLead"/>), x the speed mult x 3, its length at most 0.8 x the <paramref name="seek"/>; one pointing behind the target's way
    /// is then turned to the side of that way it is on, its length kept (<c>FUN_1402e9530</c>). Within reach of the lead point only, it holds the
    /// chaser off the runner there.
    /// </summary>
    static Vector2 PassPush(in CharacterHot target, Vector3 me, float rs, float toLead, float seek, float mult)
    {
        float magnitude = (1 - toLead / (rs + PassReach)) * 100;
        var away = new Vector2(me.X - target.Position.X, me.Z - target.Position.Z);
        if (!(magnitude > 0) || away.LengthSquared() < 1e-8f) return Vector2.Zero;

        float length = MathF.Min(magnitude * mult * PassPushScale, PassSeekShare * seek);
        var push = Vector2.Normalize(away) * length;
        var heading = new Vector2(target.Velocity.X, target.Velocity.Z);
        if (heading.LengthSquared() < 1e-8f) return push;

        heading = Vector2.Normalize(heading);
        if (Vector2.Dot(push, heading) >= 0) return push;

        var side = new Vector2(heading.Y, -heading.X);
        return (Vector2.Dot(side, push) > 0 ? side : -side) * MathF.Abs(length);
    }

    /// <summary>
    /// The side-step snap: forward/back, or sideways while strafing; the other part is damped.
    /// </summary>
    static Vector2 Snap(Vector2 vel, Vector2 face, bool strafing)
    {
        var sideAxis = new Vector2(face.Y, -face.X);
        float z = Vector2.Dot(vel, face), x = Vector2.Dot(vel, sideAxis);

        return strafing ? face * (z * StrafeDamping) + sideAxis * x : face * z + sideAxis * (x * StrafeDamping);
    }

    /// <summary>
    /// The speed a character's first fight starts the ramp at (the steering's constructor, <b>Verified</b>).
    /// </summary>
    const float FirstSpeed = 20;

    /// <summary>
    /// One step of the speed ramp (<see cref="CharacterCold.SteerSpeed"/>, <c>FUN_1402af1e0</c>, <b>Verified</b>): up by
    /// <see cref="MovementSystem.Acceleration"/> a second, never over <paramref name="top"/>. It climbs in the footwork and while standing in it too,
    /// so a fighter whose foe breaks away sets off at pace.
    /// </summary>
    internal static void RampSpeed(CharacterCold cold, float top, float dt)
    {
        float from = cold.SteerSpeed > 0 ? cold.SteerSpeed : FirstSpeed;
        cold.SteerSpeed = MathF.Min(from + MovementSystem.Acceleration * dt, top);
    }

    /// <summary>
    /// The caps: facing forward the speed ramp (up to the limit and its top speed; never over the footwork's 18 unless running), backing off 16,
    /// sideways 18.
    /// </summary>
    static Vector2 Cap(Vector2 vel, Vector2 face, SteerState s, CharacterCold cold, float maxSpeed)
    {
        float speed = vel.Length();
        if (speed <= 1e-4f) return vel;

        float top = MathF.Min(s.Limit, maxSpeed);

        var dir = vel / speed;
        float dot = Vector2.Dot(dir, face);
        float cap = dot > 0.5f ? (cold.CombatRunning ? MathF.Min(top, cold.SteerSpeed) : top) : dot < -0.5f ? BackSpeed : SideSpeed;
        if (!cold.CombatRunning) cap = MathF.Min(cap, FootworkCap);

        return speed > cap ? dir * cap : vel;
    }

    /// <summary>
    /// The flat unit vector to the character it faces, or <paramref name="line"/> (to the band target) when that one is unset, gone or on its spot.
    /// With <paramref name="aimedAhead"/> <paramref name="line"/> points at the band target's aim point (<see cref="SeekPoint"/>), so the fighter
    /// faces the target's own place instead.
    /// </summary>
    static Vector2 Facing(ReadOnlySpan<CharacterHot> prev, int i, SteerState s, Vector2 line, bool aimedAhead)
    {
        int f = s.Face;
        if (!aimedAhead && f == s.Target) return line;
        if ((uint)f >= (uint)prev.Length || f == i || !prev[f].Alive) f = s.Target;
        if ((uint)f >= (uint)prev.Length || f == i || !prev[f].Alive) return line;
        var flat = new Vector2(prev[f].Position.X - prev[i].Position.X, prev[f].Position.Z - prev[i].Position.Z);
        return flat.LengthSquared() < 1e-6f ? line : Vector2.Normalize(flat);
    }

    /// <summary>
    /// The smoothing window for ticks of <paramref name="dt"/> seconds: the samples covering <see cref="FilterLength"/> frames at 60 fps, the weights
    /// decaying 0.8 per 60 fps frame (engine reading for ticks longer than a frame: fewer samples, each weight ratio 0.8^(60 dt)).
    /// </summary>
    internal static (int Count, float Ratio) FilterWeights(float dt)
    {
        float frames = 60 * dt;
        return (Math.Clamp((int)MathF.Round(FilterLength / frames), 1, FilterLength), StrictMathF.Pow(FilterDecay, frames));
    }

    /// <summary>
    /// The smoothing of one axis (<c>MotionFilter::Apply</c>), a weighted mean with the newest sample first.
    /// </summary>
    internal static float Filter(float[] history, float sample, (int Count, float Ratio) filter)
    {
        Array.Copy(history, 0, history, 1, filter.Count - 1);
        history[0] = sample;
        float w = 1, sum = 0, weights = 0;
        for (int k = 0; k < filter.Count; k++)
        {
            sum += history[k] * w;
            weights += w;
            w *= filter.Ratio;
        }
        return sum / weights;
    }
}