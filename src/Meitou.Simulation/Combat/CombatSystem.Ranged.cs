using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Combat;

/// <summary>
/// Engine choices of the ranged fight where the research stops (each is labelled in docs/simulation.md "Combat", ranged).
/// </summary>
public static class RangedTuning
{
    /// <summary>
    /// Height of the barrel above the feet and how far ahead of the body it is (units): the original fires from the crossbow's <c>barrel pos</c> on
    /// the posed hands (docs/game/combat.md "Shot origin"), which the simulation does not pose; a human's in-hand muzzle measured 13 to 15 up and 6
    /// to 9 ahead in Meitou's renderer.
    /// </summary>
    public const float BarrelHeight = 15, BarrelForward = 8;

    /// <summary>
    /// Height above the feet the aim point (the original's bone <c>Bip01 Spine2</c>) stands for on a standing human of standard height (hull height
    /// 17; scaled with hull height for other upright people, while animals and lying bodies aim at <see cref="CombatSystem.HullHalf"/>'s Y).
    /// </summary>
    public const float AimHeight = 13;

    /// <summary>
    /// While closing in, the ray towards the target must meet the terrain or a building beyond the target this long (seconds) before the shooter
    /// stops and aims again (<c>FUN_140438c70</c>, <c>DAT_14168955c</c> 0.3).
    /// </summary>
    public const float ClearToAim = 0.3f;

    /// <summary>
    /// What a new target sets the closing timer to (<c>FUN_1404371f0</c>, 5.0): the first ray that passes after it stops the walk at once.
    /// </summary>
    public const float NewTargetClear = 5;

    /// <summary>
    /// The shooter's closing ray stands this high above both feet (<c>FUN_140438c70</c>, <c>DAT_141685340</c> 5.0); only its direction is used.
    /// </summary>
    public const float ClosingRayHeight = 5;

    /// <summary>
    /// How far the closing ray looks for the ground (units): the original's physics ray is unbounded (<c>raycastClosestShape</c> to <c>FLT_MAX</c>)
    /// and meets the terrain of the loaded zones, the shooter's and its neighbours: up to two zones off (engine choice, Meitou's terrain does not
    /// end there).
    /// </summary>
    public const float RayReach = 2 * Data.World.WorldLayout.ZoneSize;

    /// <summary>
    /// How far the closing ray looks for a building behind the target where no ground is met (units; engine choice, as <see cref="RayReach"/>).
    /// </summary>
    public const float RayBuildingReach = 2000;

    /// <summary>
    /// Spacing of the terrain samples along the closing ray past its target (units), where only whether it meets the ground counts.
    /// </summary>
    public const float RayTerrainStep = 100;

    /// <summary>
    /// The settings' <c>harpoonLimit</c> default and range (<see cref="CombatSystem.StuckLimit"/> is the live value).
    /// </summary>
    public const int DefaultStuckLimit = 60, MinStuckLimit = 10, MaxStuckLimit = 10000;

    /// <summary>
    /// Spacing of the terrain samples along a line of fire and along a bolt's step (units).
    /// </summary>
    public const float TerrainStep = 20, FlightTerrainStep = 5;

    /// <summary>
    /// Length of the pieces a long line of fire is cut into for the neighbour grid (units).
    /// </summary>
    public const float LineChunk = 100;

    /// <summary>
    /// The largest body radius a melee zone is tested against (the biggest animals' footprints are about this).
    /// </summary>
    public const float MaxBodyRadius = 30;

    /// <summary>
    /// The largest horizontal reach of a click hull from its feet the grid queries allow for (the biggest hulls, Leviathan and Big-Bones, are 75
    /// square: 53 corner to centre; an animal's size factor can grow it).
    /// </summary>
    public const float MaxHullReach = 80;
}

/// <summary>
/// The ranged fight: the crossbow controller, its shots and reloads, the bolts in flight and their hits, and the line of fire.
/// </summary>
public sealed partial class CombatSystem : IProjectileSource
{
    /// <summary>
    /// The <see cref="Effect.Kind"/> of a shot: <c>Arg</c> is the shooter's shot number; the target is the shooter's target.
    /// </summary>
    public const int FireEffect = 2;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a finished reload (target = the shooter): one bolt is taken from its inventory.
    /// </summary>
    public const int ReloadEffect = 3;

    /// <summary>
    /// Seconds the shot pose is shown after a bolt leaves (engine).
    /// </summary>
    public const float ShotSeconds = 0.3f;

    /// <summary>
    /// The bolts in flight and stuck in the ground.
    /// </summary>
    readonly ProjectileFlight _projectiles = new();

    /// <summary>
    /// The state of <see cref="FirstHull"/>'s grid query.
    /// </summary>
    struct LineScan
    {
        /// <summary>
        /// The characters the query reads.
        /// </summary>
        public CharacterTable Table;
        /// <summary>
        /// The shooter's slot (never hit).
        /// </summary>
        public int Self;
        /// <summary>
        /// The segment's start and its whole length as a vector.
        /// </summary>
        public Vector3 From, Seg;
        /// <summary>
        /// The segment fraction of the nearest hull entry so far (1: none).
        /// </summary>
        public float Best;
        /// <summary>
        /// The slot whose hull is entered first so far (-1: none).
        /// </summary>
        public int Hit;
    }

    /// <summary>
    /// The cover roll of a bolt: a function of the victim, the bolt and the armour piece.
    /// </summary>
    readonly struct BoltCover(ulong seed, ulong victimKey, int bolt) : ICoverRoll
    {
        /// <summary>
        /// The roll for armour <paramref name="piece"/> covering the bolt.
        /// </summary>
        public float Roll(int piece) =>
            CombatRolls.Float(seed, victimKey, CombatRoll.Cover, ((ulong)0xB017 << 48) ^ ((ulong)(uint)bolt << 8) ^ (uint)piece);
    }

    #region Projectiles

    /// <summary>
    /// Bolts in flight (for tests and the HUD).
    /// </summary>
    public int ProjectilesInFlight => _projectiles.InFlight;

    /// <summary>
    /// Bolts fired so far.
    /// </summary>
    public int ProjectilesFired => _projectiles.Fired;

    /// <summary>
    /// The bolts as the snapshot shows them (<see cref="ProjectileFlight.Publish"/>).
    /// </summary>
    public IReadOnlyList<ProjectileSnapshot> PublishProjectiles() => _projectiles.Publish();

    #endregion

    #region Geometry

    /// <summary>
    /// The muzzle of a crossbow held by <paramref name="c"/>: in front of it by <see cref="RangedTuning.BarrelForward"/>
    /// at <see cref="RangedTuning.BarrelHeight"/>.
    /// </summary>
    static Vector3 Barrel(in CharacterHot c) =>
        c.Position + new Vector3(StrictMathF.Sin(c.Yaw) * RangedTuning.BarrelForward, RangedTuning.BarrelHeight,
            StrictMathF.Cos(c.Yaw) * RangedTuning.BarrelForward);

    /// <summary>
    /// The aim point (<c>FUN_140436d10</c>): the target's spine (<c>Bip01 Spine2</c> for people, <c>Bip01 Spine1</c> for animals) plus its velocity
    /// times the bolt's flight time over the distance from the barrel (the lead, <b>Verified</b> in the disassembly). Meitou has no posed simulation
    /// skeleton: an animal or lying body aims at the vertical centre of its click hull (<see cref="HullHalf"/> Y), an upright person at
    /// <see cref="RangedTuning.AimHeight"/> scaled by its hull height relative to the 17-unit human hull.
    /// </summary>
    static Vector3 AimPoint(Vector3 barrel, in CharacterHot target, CharacterCold? cold, float shotSpeed)
    {
        float height = AimHeightOf(cold);
        var spine = target.Position + new Vector3(0, height, 0);
        float flight = Vector3.Distance(barrel, spine) / MathF.Max(shotSpeed, 1);

        return spine + target.Velocity * flight;
    }

    /// <summary>
    /// Height above the feet to aim at for <paramref name="cold"/>: the hull centre for animals (whose <c>Bip01 Spine1</c> lies mid-hull and whose
    /// hulls can be shorter than 13, such as bonedogs and goats) and lying bodies; for upright people, <see cref="RangedTuning.AimHeight"/> scaled
    /// with the hull height relative to a standard 17-unit human hull.
    /// </summary>
    static float AimHeightOf(CharacterCold? cold)
    {
        if (cold is not { Race: not null }) return RangedTuning.AimHeight;

        float halfY = HullHalf(cold).Y;
        if (Lying(cold) || Factions.SquadRegistry.IsAnimal(cold)) return halfY;

        return RangedTuning.AimHeight * (halfY / 8.5f);
    }

    /// <summary>
    /// Whether a character lies on the ground: prone (crawling, staying low) or down (knocked out or dead).
    /// </summary>
    static bool Lying(CharacterCold c) => c.Medical is { Prone: true } or { Incapacitated: true };

    /// <summary>
    /// Half the size of a character's click hull (<c>CharMovement +0x3b0</c>, a kinematic PhysX box in collision group 0 that the rays of bolts and
    /// of the line of fire hit; built by <c>FUN_140661a70</c>, docs/game/combat.md "Line of fire and the hit shape"): the race's <c>hull size X, Y,
    /// Z</c>, Y = max(X, Z) while it is not upright (prone state not 0; Meitou: also while it is down, <see cref="Shootable"/>), all times half the
    /// size factor (slot 0x390), Y also times the look's height (the appearance's <c>characterHeight</c>). The box is not turned with the character.
    /// </summary>
    internal static Vector3 HullHalf(CharacterCold c)
    {
        var race = c.Race!;
        float x = race.HullX, y = race.HullY, z = race.HullZ;
        if (Lying(c)) y = MathF.Max(x, z);

        float k = 0.5f * (c.Medical?.ScaleK ?? 1);
        float height = c.Appearance is { } look ? CharacterShape.MovementScaleOf(look) : 1;

        return new Vector3(x * k, y * k * height, z * k);
    }

    /// <summary>
    /// How far above the feet a character's name tag stands (<c>FUN_1406e9340</c>, docs/game/perception.md): the race's <c>hull size Y</c>, or
    /// <c>hull size Z</c> while it is not upright, times the size factor (slot 0x390) and the look's height, plus 5. Fixed between posture changes, so
    /// the tag does not follow the run's bob.
    /// </summary>
    internal static float NameTagHeight(CharacterCold c)
    {
        if (c.Race is not { } race) return CharacterSnapshot.PersonTagHeight;

        float hull = Lying(c) ? race.HullZ : race.HullY;
        float height = c.Appearance is { } look ? CharacterShape.MovementScaleOf(look) : 1;

        return hull * (c.Medical?.ScaleK ?? 1) * height + 5;
    }

    /// <summary>
    /// Where a segment from <paramref name="from"/> along <paramref name="seg"/> first enters a click hull standing on <paramref name="feet"/> (an
    /// axis-aligned box of half size <paramref name="half"/>, its bottom at the feet), as a fraction of the segment in [0, 1].
    /// </summary>
    internal static bool HitHull(Vector3 from, Vector3 seg, Vector3 feet, Vector3 half, out float t)
    {
        float t0 = 0, t1 = 1;
        t = 0;
        if (!Slab(from.X, seg.X, feet.X - half.X, feet.X + half.X, ref t0, ref t1)) return false;
        if (!Slab(from.Y, seg.Y, feet.Y, feet.Y + 2 * half.Y, ref t0, ref t1)) return false;
        if (!Slab(from.Z, seg.Z, feet.Z - half.Z, feet.Z + half.Z, ref t0, ref t1)) return false;

        t = t0;
        return true;
    }

    /// <summary>
    /// Narrows [<paramref name="t0"/>, <paramref name="t1"/>] to where the segment's coordinate (start <paramref name="o"/>, change
    /// <paramref name="d"/>) is within [lo, hi].
    /// </summary>
    static bool Slab(float o, float d, float lo, float hi, ref float t0, ref float t1)
    {
        if (MathF.Abs(d) < 1e-8f) return o >= lo && o <= hi;

        float a = (lo - o) / d, b = (hi - o) / d;
        if (a > b) (a, b) = (b, a);

        t0 = MathF.Max(t0, a);
        t1 = MathF.Min(t1, b);
        return t0 <= t1;
    }

    /// <summary>
    /// Whether <paramref name="shooter"/> (of <paramref name="faction"/>) counts <paramref name="other"/> as an enemy for the line of fire and
    /// friendly fire.
    /// </summary>
    internal bool Hostile(World world, int shooter, int shooterGeneration, int faction, int target, int other)
    {
        if (other == target) return true;

        ref readonly var o = ref _read[other];
        if (o.TargetSlot == shooter && o.TargetGeneration == shooterGeneration) return true;

        var table = world.Characters;
        var oc = table.Cold(other);
        if (oc is null) return false;

        // The character's enemy test (Character slot 125) while the shooter lives: the squads' temporary enemies, else the faction relations; a
        // shooter gone, its faction's relations, and without a table (hand-built worlds) another faction.
        bool shooterHere = table.Previous[shooter].Generation == shooterGeneration && table.Cold(shooter) is not null;
        if (shooterHere) return CharacterFacts.RegardsEnemy(world, Memory, Relations, shooter, table.Cold(shooter)!, other, oc, disguise: true);

        return CharacterFacts.RegardsEnemy(Relations, faction, oc.Faction);
    }

    /// <summary>
    /// Has a click hull for bolts and the line of fire: alive, with a body, not carried (the original takes the hull away while a whole-body or carry
    /// ragdoll runs, <c>FUN_1405d0db0</c> → <c>FUN_14065fe40</c>, <b>Observed</b>, and a down body is struck through its ragdoll's own bodies;
    /// Meitou has no ragdoll bodies for bolts, so a down body keeps a lying hull, <see cref="HullHalf"/>).
    /// </summary>
    internal static bool Shootable(ReadOnlySpan<CharacterHot> state, CharacterTable table, int slot) =>
        state[slot].Alive && table.Cold(slot) is { CarriedBy.IsNone: true, Race: not null, Medical: not null };

    /// <summary>
    /// The fire decision's line of fire (<c>FUN_140437ad0</c>, docs/game/combat.md "Line of fire and the hit shape"): a ray from
    /// <paramref name="from"/> through <paramref name="to"/> (the original's is unbounded; here <paramref name="reach"/> long at least) and the first
    /// thing it meets (<see cref="FirstMet"/>), as <see cref="FireDecision"/> takes it.
    /// </summary>
    int LineOfFire(World world, int self, int target, Vector3 from, Vector3 to, int faction, float reach) =>
        FireDecision(world, self, target, faction, FirstMet(world, self, from, to, reach));

    /// <summary>
    /// What a line of fire meets first: the click hull of <see cref="Hull"/> (-1: none first), or a building where the segment
    /// <see cref="From"/> + <see cref="Seg"/> x <see cref="At"/> meets it (<see cref="Building"/>), or the terrain or nothing; <see cref="Ready"/>
    /// false while buildings on the way are still being read.
    /// </summary>
    readonly record struct LineMet(int Hull, bool Building, bool Ready, Vector3 From, Vector3 Seg, float At);

    /// <summary>
    /// The first thing a ray from <paramref name="from"/> through <paramref name="to"/>, <paramref name="reach"/> long at least, meets of the click
    /// hulls, the terrain and the buildings.
    /// </summary>
    LineMet FirstMet(World world, int self, Vector3 from, Vector3 to, float reach)
    {
        var seg = to - from;
        float length = seg.Length();
        if (length < 1e-3f) return new(-1, false, true, from, seg, -1);

        seg *= MathF.Max(length, reach) / length;
        length = MathF.Max(length, reach);
        int hit = FirstHull(world, self, from, seg, length, out float atHull);

        // The terrain and the buildings only up to the first hull: whichever comes first decides.
        var solidSeg = hit >= 0 ? seg * atHull : seg;
        float solid = ShotHit(world, from, solidSeg, RangedTuning.TerrainStep, out bool building, out bool ready);

        return solid < 0 ? new(hit, false, ready, from, solidSeg, -1) : new(-1, building, ready, from, solidSeg, solid);
    }

    /// <summary>
    /// Where a shot's segment (a line of fire, the closing ray, a bolt's step with <paramref name="foliage"/>) first meets the terrain or a building
    /// (<see cref="SolidHits"/>; <paramref name="ready"/> as there), and with
    /// <see cref="GatesStopShots"/> a shut gate's leaf (<see cref="GateLeaves"/>), which counts as a building; -1 when it meets none.
    /// </summary>
    internal float ShotHit(World world, Vector3 from, Vector3 seg, float terrainStep, out bool building, out bool ready, bool foliage = false)
    {
        float hit = SolidHits.Hit(world.Walkability, Buildings, from, seg, terrainStep, out building, out ready, foliage: foliage);
        if (!GatesStopShots) return hit;

        float gate = GateLeaves.Hit(world.Fixtures, from, seg, hit < 0 ? 1 : hit);
        if (gate < 0) return hit;

        building = true;
        return gate;
    }

    /// <summary>
    /// The decision on what a line of fire met first (<c>FUN_140437ad0</c>): a hull of one the shooter does not count an enemy holds the shot (2),
    /// any enemy's lets it go (1), the target's included; the terrain lets it go (it names no object); a building closes in (0) when it is nearer
    /// the shooter than the target is (feet to feet), else lets it go; nothing met fires. Buildings on the way still being read hold it (engine
    /// choice).
    /// </summary>
    int FireDecision(World world, int self, int target, int faction, LineMet met)
    {
        var prev = world.Characters.Previous;

        // The buildings on the way still being read: hold fire until they are known rather than shoot through a wall.
        if (!met.Ready) return 2;

        if (met.Hull >= 0) return Hostile(world, self, prev[self].Generation, faction, target, met.Hull) ? 1 : 2;
        if (!met.Building) return 1;

        var at = met.From + met.Seg * met.At;
        return Vector3.DistanceSquared(prev[self].Position, prev[target].Position) < Vector3.DistanceSquared(at, prev[self].Position) ? 1 : 0;
    }

    /// <summary>
    /// The character whose click hull the segment enters first (the shooter's own left out), -1 for none, and where (<paramref name="at"/>, a
    /// fraction of the segment). The grid is queried piece by piece from the start; a piece's query finds every hull entered within it, so a hull
    /// entered within the pieces done ends the search.
    /// </summary>
    int FirstHull(World world, int self, Vector3 from, Vector3 seg, float length, out float at)
    {
        var scan = new LineScan { Table = world.Characters, Self = self, From = from, Seg = seg, Best = 1, Hit = -1 };
        int chunks = Math.Max(1, (int)MathF.Ceiling(length / RangedTuning.LineChunk));
        for (int k = 0; k < chunks; k++)
        {
            var mid = from + seg * ((k + 0.5f) / chunks);
            world.Grid.Query(mid.X, mid.Z, length / chunks * 0.5f + RangedTuning.MaxHullReach, ref scan, static (int other, ref LineScan st) =>
            {
                if (other == st.Self || other == st.Hit) return;

                var state = st.Table.Previous;
                if (!Shootable(state, st.Table, other)) return;
                if (!HitHull(st.From, st.Seg, state[other].Position, HullHalf(st.Table.Cold(other)!), out float t)) return;
                if (t < st.Best || t == st.Best && other < st.Hit)
                {
                    st.Best = t;
                    st.Hit = other;
                }
            });
            if (scan.Hit >= 0 && scan.Best <= (k + 1f) / chunks) break;
        }

        at = scan.Best;
        return scan.Hit;
    }

    #endregion

    #region Controller

    /// <summary>
    /// A threat within <see cref="RetaliationSystem.ImmediateReach"/> (the planner's <c>iAmBeingMeleeAttacked immediate</c>, Character +0x2b0,
    /// recomputed by <c>FUN_1404378f0</c> over the threats list, <b>Verified</b>; docs/game/combat.md "Fight lifecycle and orders"): one of the
    /// senses' threats (<see cref="SenseBlock.Threats"/>) by full 3D squared distance (strictly under the reach squared), not down (staying low or
    /// crawling still count), not in a bed or cage, not carried, not getting up, and not behind a gate that is not open between them
    /// (<c>FUN_140598450</c>, <see cref="Locks.LockSystem.NotBlocked"/>). The threats a <c>FUN_1405cb0a0</c> push put there count until the think
    /// after it (<see cref="SenseBlock.Pushes"/>).
    /// </summary>
    internal bool ImmediateThreat(World world, int self)
    {
        if (CharacterFacts.Senses(world, self) is not { } senses) return false;

        return AnyImmediate(world, self, senses.Threats) || AnyImmediate(world, self, senses.Pushes(world.Tick));
    }

    /// <summary>
    /// Whether one of <paramref name="threats"/> is an immediate threat to <paramref name="self"/> (<see cref="ImmediateThreat"/>).
    /// </summary>
    bool AnyImmediate(World world, int self, IReadOnlyList<CharacterId> threats)
    {
        foreach (var id in threats)
            if (IsImmediate(world, self, id)) return true;

        return false;
    }

    /// <summary>
    /// Whether <paramref name="id"/> stands as an immediate threat to <paramref name="self"/> (<c>FUN_1404378f0</c>): alive, not down, free (not in
    /// a bed or cage, not carried), not getting up, strictly within <see cref="RetaliationSystem.ImmediateReach"/> by full 3D distance and not
    /// behind a closed gate. Reads the last tick's state.
    /// </summary>
    bool IsImmediate(World world, int self, CharacterId id)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int a = id.Slot;
        if ((uint)a >= (uint)prev.Length || !prev[a].Alive || prev[a].Generation != id.Generation || _read[a].Down) return false;
        if (table.Cold(a) is not { } c || c.InSomething != global::Meitou.Simulation.Locks.HeldState.None || !c.CarriedBy.IsNone
            || CharacterFacts.GettingUp(c, world.Tick))
            return false;

        var here = prev[self].Position;
        var at = prev[a].Position;

        // Full 3D squared distance, strictly under the reach squared (FUN_1404378f0).
        if (Vector3.DistanceSquared(at, here) >= RetaliationSystem.ImmediateReach * RetaliationSystem.ImmediateReach) return false;

        return Locks is not { } locks || locks.NotBlocked(world, here, at);
    }

    /// <summary>
    /// The drawn-weapon kind of the fighter's melee weapon; none unarmed. A person's WEAPON of no skill class (a <c>skill category</c> of 6 too)
    /// animates as <c>1 handed</c>, the crossbow's kind, so it carries <see cref="WeaponKinds.MeleeMark"/> too and every "is the crossbow drawn"
    /// test answers no for it, as the original's, which ask the item in hand whether it is a crossbow (docs/game/combat.md "Arms"). No base weapon
    /// a person can hold is of that kind (only the creatures' natural weapons are). An animal's natural weapon keeps the plain kind, which those
    /// tests read as a drawn crossbow, as before.
    /// </summary>
    internal static WeaponKinds MeleeDrawn(Fighter f)
    {
        if (f.Weapon is not { } w || f.Unarmed) return WeaponKinds.None;

        var kind = HandHold.OfCategory(w.Data.AnimationCategory).Weapon;
        return kind == WeaponKinds.OneHanded && !f.IsAnimal ? kind | WeaponKinds.MeleeMark : kind;
    }

    /// <summary>
    /// Chooses crossbow or melee for a fighting character that carries a crossbow (the planner's desires, docs/game/combat.md "Fight lifecycle and
    /// orders", melee or shooting): in Ranged mode (on for every NPC, the player's toggle for its characters) the crossbow while it has shots or
    /// ammunition and no threat is within <see cref="RetaliationSystem.ImmediateReach"/>, melee otherwise; out of Ranged mode never the crossbow. A
    /// character without a crossbow is left alone; one whose crossbow is taken off while shooting turns to melee. A reload in progress is paused,
    /// not abandoned, when the controller stops or the fighter turns to melee: the original's reload timer and flag (controller <c>+0x78</c>,
    /// <c>+0x80</c>) are written only by the reload step and the constructor, so it resumes where it was the next time the crossbow is used
    /// (docs/game/combat.md "Turrets", fire gate). A fight without a target keeps the crossbow and the controller (its reload counts on); the
    /// fight's end stops it.
    /// </summary>
    void ChooseMode(World world, int i, ref CombatSlot s, CharacterCold cold, bool fighting)
    {
        var fighter = cold.Fighter!;
        if (fighter.Crossbow is not { } x)
        {
            // The crossbow taken off mid-fight: the fighter turns to melee (or martial arts), as in the original.
            if (s.Ranged) StopShooting(ref s, cold, fighter);
            return;
        }

        if (!fighting)
        {
            // Still in the fight without a target (the controller's state 3): the controller runs on, its reload with it (FUN_140438c70 sets the fire
            // gate's flag before it looks for a target).
            if (s.Ranged && cold.InCombat && CanShoot(s, cold, x)) return;
            if (s.Ranged || s.RangedState != 0 || s.ClearTime != 0 || s.Steady != 0)
            {
                // The fight is over: the controller stops (a reload in progress is paused; the bolts loaded stay loaded).
                s.Ranged = false;
                cold.RangedCombatMode = false;
                s.RangedState = 0;
                s.ClearTime = 0;
                s.Steady = 0;
            }

            return;
        }

        bool can = CanShoot(s, cold, x);
        if (s.Dry == can) s.Dry = !can;

        // Ranged mode takes the crossbow however close the target is (between swings): melee is x0.1 against shooting's 1, and a threat within 40
        // refuses the shooting rows.
        bool rangedMode = Orders.RangedMode(cold);

        // Block does not stop it: neither the shooting desire (FUN_140598260) nor the gate reads isDefensiveMode.
        bool want = can && world.Players.Sparring.Opponent(i) is null && rangedMode && !ImmediateThreat(world, i) && (s.Ranged || s.AttackTech < 0);
        if (want == s.Ranged) return;

        s.Ranged = want;
        if (want)
        {
            s.ReactTech = -1;
            s.ClearHeldBlock();
        }
        else cold.RangedCombatMode = false;
        s.RangedState = want ? (byte)RangedStates.Aiming : (byte)0;
        s.Steady = want ? RangedFormulas.SteadyAim + RangedFormulas.AimRaise : 0;
        s.ClearTime = 0;
        cold.DrawnWeapon = want ? HandHold.OfCategory((int)WeaponCategory.Bow).Weapon : MeleeDrawn(fighter);
    }

    /// <summary>
    /// Leaves the ranged controller for melee: its state cleared, the melee weapon (or none) drawn.
    /// </summary>
    static void StopShooting(ref CombatSlot s, CharacterCold cold, Fighter fighter)
    {
        s.Ranged = false;
        cold.RangedCombatMode = false;
        s.RangedState = 0;
        s.ClearTime = 0;
        s.Steady = 0;
        cold.DrawnWeapon = MeleeDrawn(fighter);
    }

    /// <summary>
    /// The shooting gate (<c>FUN_1407f2840</c>, docs/game/combat.md "Arms"): bolts loaded or ammunition, both arms (a crossbow is weapon category
    /// Bow, <c>FUN_1409991d0</c>; losing one puts it away, <c>FUN_1405cc230</c>), the posture (vfunc 0x368) 0 (not staying low or crawling) and, for
    /// the shooting rows' <c>!me swim</c> (139), not swimming (water state 3).
    /// </summary>
    static bool CanShoot(in CombatSlot s, CharacterCold cold, CrossbowInstance x)
    {
        bool hasAmmo = x.InfiniteAmmo || Ammunition.FirstCarried(cold.Inventory, x.Data) >= 0;
        return (s.Loaded > 0 || hasAmmo) && cold.Medical is not { BothArmsWork: false }
            && cold.Medical is not { Prone: true } && cold.WaterState != 3;
    }

    /// <summary>
    /// One tick of the ranged controller (<c>FUN_140438c70</c>, the reload <c>FUN_140437ce0</c>, the fire decision <c>FUN_140437ad0</c>;
    /// docs/game/combat.md "Turrets" and "Line of fire and the hit shape"): reload when empty (one bolt taken at the end, through
    /// <see cref="ReloadEffect"/>), with a target or without one (state 3, the reload runs on); out of range or with a building in the way, close in
    /// (the pursuit system walks) until the ray towards the target meets something beyond it for <see cref="RangedTuning.ClearToAim"/>; in range,
    /// hold the aim for the steady time and fire (<see cref="FireEffect"/>) unless one it does not count an enemy is first on the line. XP: crossbows
    /// and dexterity while reloading, crossbows and perception while aiming.
    /// </summary>
    void TickRanged(World world, int i, ref CombatSlot s, CharacterCold cold, EffectBuffer effects, int now, float dt)
    {
        // The shooting task's update sets Character +0x198 to Crossbows (35) every tick (Task_RangedAttack FUN_14033bfb0): the HUD's Current
        // Skill line.
        cold.UseSkill(StatsEnumerated.Crossbows, world.Tick);
        cold.RangedCombatMode = true;
        if (s.Loaded <= 0)
        {
            Reload(world, i, ref s, cold, effects, dt);
            return;
        }

        int t = s.TargetSlot;
        if (t < 0)
        {
            s.RangedState = (byte)RangedStates.NoTarget;
            return;
        }

        var prev = world.Characters.Previous;
        var x = cold.Fighter!.Crossbow!;
        var barrel = Barrel(prev[i]);
        float h = RangedFormulas.HeightFactor(prev[i].Position.Y, prev[t].Position.Y);
        var (range, _) = Flight(x, s.LoadedKind);
        bool inRange = RangedFormulas.InRange(Vector3.DistanceSquared(prev[i].Position, prev[t].Position), range, h);
        if (s.RangedState == (byte)RangedStates.Closing)
        {
            if (Orders.Holding(cold))
            {
                s.ClearTime = 0;
                s.RangedState = (byte)RangedStates.Aiming;
                s.Steady = RangedFormulas.SteadyAim + RangedFormulas.AimRaise;
            }
            else
            {
                Close(world, i, t, ref s, barrel, inRange, dt);
                return;
            }
        }

        if (!inRange)
        {
            if (!Orders.Holding(cold)) StartClosing(ref s);
            return;
        }

        Aim(world, i, t, ref s, cold, effects, barrel, now, dt);
    }

    /// <summary>
    /// The reload (<c>FUN_140437ce0</c>): an empty crossbow starts one of <see cref="RangedFormulas.ReloadTime"/> (none without ammunition: dry),
    /// counts it down with crossbows and dexterity XP and at its end holds <c>num shots</c>, the aim steadied again; a reload cut off resumes where
    /// it stopped.
    /// </summary>
    void Reload(World world, int i, ref CombatSlot s, CharacterCold cold, EffectBuffer effects, float dt)
    {
        var fighter = cold.Fighter!;
        var x = fighter.Crossbow!;
        s.RangedState = (byte)RangedStates.Reloading;
        if (s.ReloadLeft <= 0)
        {
            if (!x.InfiniteAmmo && Ammunition.FirstCarried(cold.Inventory, x.Data) < 0)
            {
                s.Dry = true;
                return;
            }

            float skill = RangedFormulas.SkillBlend(Eff(cold, StatsEnumerated.Crossbows), Eff(cold, StatsEnumerated.Dexterity));
            float rate = Filtered(world, i, CombatSpeedKind.Reload, 1);
            s.ReloadTime = RangedFormulas.ReloadTime(skill, x.Stats.ReloadMin, x.Stats.ReloadMax) / rate;
            s.ReloadLeft = s.ReloadTime;
        }

        s.ReloadLeft -= dt;
        float xpSeconds = world.FrameSeconds(dt);
        _xp.Continuous(cold.Stats!, cold.Race!, StatsEnumerated.Crossbows, xpSeconds, RangedFormulas.CrossbowXp, ExperienceSource.Ranged);
        _xp.Continuous(cold.Stats!, cold.Race!, StatsEnumerated.Dexterity, xpSeconds, RangedFormulas.DexterityReloadXp, ExperienceSource.Ranged);
        if (s.ReloadLeft > 0) return;

        s.ReloadLeft = 0;
        s.Loaded = x.NumShots;
        s.LoadedKind = LoadedKind(cold, x);
        cold.CrossbowShots = s.Loaded;
        s.Steady = RangedFormulas.SteadyAim + RangedFormulas.AimRaise;
        s.RangedState = (byte)RangedStates.Aiming;
        // RangedController::updateReload (0x140437da8, Verified): only player-faction shooters spend carried bolts.
        if (!x.InfiniteAmmo && cold.IsPlayer) effects.Emit(i, i, ReloadEffect);
    }

    /// <summary>
    /// Meitou (docs/modding.md "Ammunition"): the ammunition a finished reload loads from a crossbow with a list: the first kind carried, in the
    /// crossbow's order; the first when none is left (the reload still loads, as before the list). Null for a crossbow without a list (every
    /// base-game one), without a search.
    /// </summary>
    static AmmoData? LoadedKind(CharacterCold cold, CrossbowInstance x)
    {
        if (x.Data.Ammo is null) return null;

        int k = x.Data.AmmoCount > 1 ? Ammunition.FirstCarried(cold.Inventory, x.Data) : 0;
        return x.Data.KindAt(Math.Max(k, 0));
    }

    /// <summary>
    /// The range and shot speed the shooter and its bolts use: the crossbow's, times the loaded ammunition's multipliers when it has one
    /// (docs/modding.md "Ammunition").
    /// </summary>
    static (float Range, float Speed) Flight(CrossbowInstance x, AmmoData? kind) =>
        kind is null ? (x.Stats.Range, x.Stats.ShotSpeed) : (x.Stats.Range * kind.RangeMult, x.Stats.ShotSpeed * kind.SpeedMult);

    /// <summary>
    /// The controller's state 1: walking towards the target, the closing timer from 0 (<c>FUN_140438c70</c> clears it only on entering the state).
    /// </summary>
    static void StartClosing(ref CombatSlot s)
    {
        s.RangedState = (byte)RangedStates.Closing;
        s.ClearTime = 0;
        s.Steady = RangedFormulas.SteadyAim + RangedFormulas.AimRaise;
    }

    /// <summary>
    /// Walking towards the target (state 1, <c>FUN_140438c70</c>): in range, the closing ray (<see cref="ClosingRayPasses"/>) passing adds to the
    /// timer and past <see cref="RangedTuning.ClearToAim"/> the shooter stops (state 0, it aims from the next tick); a ray that does not pass sets
    /// the timer to 0, as does a target hidden in another building (<see cref="IndoorTargetsNeedSight"/>). Out of range the timer stays.
    /// </summary>
    void Close(World world, int i, int t, ref CombatSlot s, Vector3 barrel, bool inRange, float dt)
    {
        if (!inRange) return;

        if (!ClosingRayPasses(world, i, t, barrel) || HidesIndoorTarget(world, i, t))
        {
            s.ClearTime = 0;
            return;
        }

        s.ClearTime += dt;
        if (s.ClearTime <= RangedTuning.ClearToAim) return;

        s.ClearTime = 0;
        s.RangedState = (byte)RangedStates.Aiming;
    }

    /// <summary>
    /// The closing ray (<c>FUN_140438c70</c> → <c>FUN_140435b40</c> with mask <c>0x87f9e04</c>: the terrain and the buildings, no characters): from
    /// the barrel along the line between the two feet (both raised <see cref="RangedTuning.ClosingRayHeight"/>), it passes when it meets something
    /// farther from the shooter than the target is (<c>FUN_1404346d0</c>). A ray that meets nothing, or crosses collision still being read before it
    /// is as far as the target, does not pass. Past the target the ground is looked for first, <see cref="RangedTuning.RayReach"/> on, and only
    /// where there is none the buildings, so collision still being read behind the target does not matter.
    /// </summary>
    bool ClosingRayPasses(World world, int i, int t, Vector3 barrel)
    {
        var prev = world.Characters.Previous;
        var line = prev[t].Position - prev[i].Position;
        float length = line.Length();
        if (length < 1e-3f) return false;

        // Where the ray is as far from the shooter as the target is: what it meets first must lie past it.
        var dir = line / length;
        var offset = barrel - prev[i].Position;
        float along = Vector3.Dot(offset, dir);
        float past = MathF.Sqrt(MathF.Max(0, along * along - offset.LengthSquared() + length * length)) - along;
        if (past > 0 && (ShotHit(world, barrel, dir * past, RangedTuning.TerrainStep, out _, out bool ready) >= 0 || !ready)) return false;

        var from = barrel + dir * MathF.Max(0, past);
        if (SolidHits.GroundHit(world.Walkability, from, dir * RangedTuning.RayReach, RangedTuning.RayTerrainStep) >= 0) return true;

        // Only a building is left to meet: the ground was just found clear, so its step is the whole segment.
        return ShotHit(world, from, dir * RangedTuning.RayBuildingReach, RangedTuning.RayBuildingReach, out _, out _) >= 0;
    }

    /// <summary>
    /// Aiming in range (state 0): crossbows and perception XP, the steady time, then the line of fire (<see cref="LineOfFire"/>): clear fires, one
    /// not counted an enemy first on it holds, a nearer building sends the shooter closer (<see cref="StartClosing"/>), as does a target hidden in
    /// another building (<see cref="IndoorTargetsNeedSight"/>).
    /// </summary>
    void Aim(World world, int i, int t, ref CombatSlot s, CharacterCold cold, EffectBuffer effects, Vector3 barrel, int now, float dt)
    {
        var x = cold.Fighter!.Crossbow!;
        s.RangedState = (byte)RangedStates.Aiming;
        float xpSeconds = world.FrameSeconds(dt);
        _xp.Continuous(cold.Stats!, cold.Race!, StatsEnumerated.Perception, xpSeconds, RangedFormulas.PerceptionXp, ExperienceSource.Ranged);
        _xp.Continuous(cold.Stats!, cold.Race!, StatsEnumerated.Crossbows, xpSeconds, RangedFormulas.CrossbowXp, ExperienceSource.Ranged);
        if (s.Steady > 0)
        {
            s.Steady -= dt;
            if (s.Steady > 0) return;
        }

        var (range, speed) = Flight(x, s.LoadedKind);
        speed = Filtered(world, i, CombatSpeedKind.Projectile, speed);
        var aim = AimPoint(barrel, world.Characters.Previous[t], world.Characters.Cold(t), speed);

        // Meitou fix: a target hidden in another building is walked to rather than shot through its walls.
        int decision = HidesIndoorTarget(world, i, t) ? 0 : LineOfFire(world, i, t, barrel, aim, cold.Faction, range);
        switch (decision)
        {
            case 0:
                if (!Orders.Holding(cold)) StartClosing(ref s);
                return;
            case 2:
                return;
        }

        effects.Emit(i, t, FireEffect, 0, default, s.Shots);
        s.Shots++;
        s.Loaded--;
        cold.CrossbowShots = s.Loaded;
        s.Steady = RangedFormulas.SteadyAim;
        s.ShotTick = now;
    }

    #endregion

    #region Shots and reloads

    /// <summary>
    /// A finished reload: one bolt of the kind loaded (<see cref="CombatSlot.LoadedKind"/>, else the crossbow's <c>ammo</c>) is taken from the
    /// shooter's inventory; observers hear it (<see cref="Items.ItemUseKind.Ammunition"/>).
    /// </summary>
    void ApplyReload(World world, in Effect e)
    {
        var cold = world.Characters.Cold(e.Source);
        if (cold?.Fighter?.Crossbow is not { } x) return;

        string ammo = _write[e.Source].LoadedKind?.StringId ?? x.Data.AmmoId;
        if (!Ammunition.UseOne(cold.Inventory, ammo, out bool unitGone)) return;

        var shooter = world.Characters.IdOf(e.Source);
        Items.ItemUseObservers.Report(world, Items.ItemUseKind.Ammunition, ammo, shooter, null, 1, unitGone);
    }

    /// <summary>
    /// A shot (<c>FUN_14043a730</c>): from the barrel towards the aim point, tilted by u x D degrees (D the deviation cone); damage U[min, max) x h,
    /// range x h, speed x (0.8 h + 0.2) with h the height factor; the friendly-fire avoidance from the shooter's skill. The bolt joins the list
    /// (flown from the next tick's schedule).
    /// </summary>
    void ApplyFire(World world, in Effect e)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int a = e.Source, t = e.Target, shot = e.Arg;
        var ac = table.Cold(a);
        if (ac?.Fighter?.Crossbow is not { } x || ac.Stats is null || ac.Medical is null || !prev[t].Alive) return;

        // Meitou: the loaded ammunition (this tick's slot, the shot's own); null for a base-game crossbow.
        var ammo = _write[a].LoadedKind;
        var (_, leadSpeed) = Flight(x, ammo);
        leadSpeed = Filtered(world, a, CombatSpeedKind.Projectile, leadSpeed);
        var barrel = Barrel(prev[a]);
        var aim = AimPoint(barrel, prev[t], table.Cold(t), leadSpeed);
        var to = aim - barrel;
        if (to.LengthSquared() < 1e-6f) return;

        float h = RangedFormulas.HeightFactor(barrel.Y, prev[t].Position.Y);
        float deviation = RangedFormulas.Deviation(x.Stats.AccuracyDeviation, Eff(ac, StatsEnumerated.Crossbows),
            Eff(ac, StatsEnumerated.Perception));
        ulong key = Rng.Key(table.IdOf(a));
        ulong counter = (ulong)(uint)shot << 3;
        float u = Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Ranged, counter));
        float spin = Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Ranged, counter + 1));
        float w = Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Ranged, counter + 2));
        var dir = RangedFormulas.Deviate(Vector3.Normalize(to), u * deviation, spin);
        var (damage, range, speed) = RangedFormulas.Bolt(x.Stats, h, w);
        if (ammo is not null)
        {
            damage *= ammo.DamageMult;
            range *= ammo.RangeMult;
            speed *= ammo.SpeedMult;
        }

        speed = Filtered(world, a, CombatSpeedKind.Projectile, speed);
        _projectiles.Add(NewBolt(world, table, a, ac, t) with
        {
            Position = barrel,
            Direction = dir,
            Speed = speed,
            RangeLeft = range,
            Damage = damage,
            Mesh = ammo is { LiveAmmoMesh.Length: > 0 } ? ammo.LiveAmmoMesh : x.Data.LiveAmmoMesh,
            Ammo = ammo,
        });
        ShotAt(world, t, ac.Faction);
        Sound(world, SoundKind.Shot, a, -1, prev[a].Position, item: x.Data.StringId);
    }

    /// <summary>
    /// A bolt of <paramref name="shooter"/> meant for <paramref name="target"/>, numbered next in firing order: who fired it and at whom, the
    /// shooter's melee attack rating (<c>FUN_140884ee0</c>, <b>Verified</b>: passed to the victim's defence/dodge XP on hit) and its friendly-fire
    /// avoidance. Its flight, damage and mesh are the caller's to set.
    /// </summary>
    Projectile NewBolt(World world, CharacterTable table, int shooter, CharacterCold cold, int target)
    {
        var prev = table.Previous;

        return new Projectile
        {
            Id = _projectiles.NextId(),
            Shooter = shooter,
            ShooterGeneration = prev[shooter].Generation,
            Target = target,
            TargetGeneration = prev[target].Generation,
            ShooterFaction = cold.Faction,
            ShooterIsPlayer = cold.IsPlayer,
            ShooterSkill = cold.Fighter is { } bf ? AttackRating(world, shooter, cold, bf) : 0,
            Avoidance = RangedFormulas.FriendlyAvoidance(Eff(cold, StatsEnumerated.FriendlyFire)),
            Passed = -1,
            Mesh = "",
        };
    }

    /// <summary>
    /// Meitou (docs/modding.md "Shots"): a mod fires <paramref name="bolt"/> in its shooter's name, an engine choice as the original has no such
    /// shot. It is that character's bolt from then on: it flies, passes or hits friends, sticks and lands as a crossbow's does
    /// (<see cref="ProjectileFlight.Fly"/>, <see cref="BoltHit"/>), with the shooter's melee attack rating (for victim XP) and friendly-fire
    /// avoidance, and its target notices the shooter (<see cref="ShotAt"/>). A <see cref="ModBolt.Turret"/> is a turret's instead: a player
    /// shooter's Assault (<see cref="TurretAssault"/>) and the harpoon's shot handler (<see cref="HarpoonAlert"/>), whose engaged-list entry the mod
    /// ends with <see cref="ModShotOver"/>. Its sound is the mod's unless it names one of the game's (<see cref="ModBolt.ShootSound"/>). Returns the
    /// bolt's number (the projectile snapshot's and the hit's <c>Sequence</c>), -1 when nothing was fired (no such shooter or target, or one not
    /// alive, as a crossbow fires at none; no direction, no speed, a start not finite). Slots of the character table; serial phases.
    /// </summary>
    public int ModShot(World world, in ModBolt bolt)
    {
        var table = world.Characters;
        int high = table.HighWater;
        if (bolt.Shooter == bolt.Target || (uint)bolt.Shooter >= (uint)high || (uint)bolt.Target >= (uint)high) return -1;
        if (table.Cold(bolt.Shooter) is not { } cold || table.Cold(bolt.Target) is null) return -1;
        if (!table.Previous[bolt.Shooter].Alive || !table.Previous[bolt.Target].Alive || !Flies(bolt)) return -1;

        var fired = NewBolt(world, table, bolt.Shooter, cold, bolt.Target) with
        {
            Turret = bolt.Turret,
            Position = bolt.From,
            Direction = Vector3.Normalize(bolt.Direction),
            Speed = bolt.Speed,
            RangeLeft = bolt.Range,
            Damage = bolt.Damage,
            Mesh = bolt.Mesh ?? "",
            TracerLength = bolt.TracerLength,
        };
        _projectiles.Add(fired);
        ShotAt(world, bolt.Target, cold.Faction);
        if (bolt.Turret) HarpoonAlert(world, bolt.Shooter, bolt.Target);
        if (bolt.ShootSound is { } sound) Sound(world, SoundKind.TurretShot, bolt.Shooter, -1, bolt.From, shootSound: sound);

        return fired.Id;
    }

    /// <summary>
    /// Whether a mod's <paramref name="bolt"/> can fly: a finite start, a direction of some length and a speed above 0 (a bolt of none would
    /// stay in flight for good, never spending its range).
    /// </summary>
    static bool Flies(in ModBolt bolt) =>
        float.IsFinite(bolt.From.X + bolt.From.Y + bolt.From.Z) && bolt.Direction.LengthSquared() is >= 1e-6f and < float.PositiveInfinity
        && bolt.Speed is > 0 and < float.PositiveInfinity && float.IsFinite(bolt.Range);

    /// <summary>
    /// Meitou (<see cref="ModShot"/>): the shooter of a mod's harpoons aims at <paramref name="target"/> no more (another target, or it left its
    /// gun), so it leaves that target's engaged list, as a turret's gunner does (<see cref="TurretAimMoved"/>). Serial phases.
    /// </summary>
    public void ModShotOver(World world, int shooter, CharacterId target)
    {
        var table = world.Characters;
        if (!target.IsNone && (uint)shooter < (uint)table.HighWater) _alerted.Remove(target.Slot, table.IdOf(shooter));
    }

    /// <summary>
    /// The target of a shot notices the shooter (<c>FUN_14043a730</c> → <c>FUN_140999d50</c>): one of a human faction's characters that senses
    /// meets the shooter's faction at once (docs/game/factions-squads-towns.md "Factions met").
    /// </summary>
    static void ShotAt(World world, int target, int faction)
    {
        if (world.Characters.Cold(target) is { } cold && PopulationSystem.MeetsFactions(cold)) world.Players.OfCharacter(cold)?.Meet(faction);
    }

    #endregion

    #region Bolt hits

    /// <summary>
    /// The bolt stays in the character it hit (<c>FUN_1406508d0</c>, <b>Observed</b>): on the struck part's <c>bone name</c>, or its <c>bone name
    /// 2</c> half the time when it has one (<c>FUN_140649fd0</c>), keeping its flight direction (here in the character's frame; the renderer fixes it
    /// to the bone, docs/game/combat.md "Bolt visuals").
    /// </summary>
    static void StickBolt(World world, in Projectile p, int v, CharacterCold dc, int part)
    {
        if (p.Mesh.Length == 0 || dc.Medical is not { } med || (uint)part >= (uint)med.Parts.Count) return;

        var template = med.Parts[part].Template;
        bool second = template.BoneName2.Length > 0 && Rng.Float(Rng.Hash(world.Seed, (ulong)(uint)p.Id, RngPurpose.Ranged, 0x426F6E65)) < 0.5f;
        string bone = second ? template.BoneName2 : template.BoneName;
        float yaw = world.Characters.Previous[v].Yaw;
        var local = Vector3.TransformNormal(p.Direction, SimRotation.AroundY(-yaw));
        (dc.StuckBolts ??= []).Add(new StuckBolt(p.Id, p.Mesh, bone, local));
    }

    /// <summary>
    /// A bolt in a body (<c>FUN_140439c90</c>): a packet of pierce = the bolt's damage, bleed 2, no penetration, through the hit pipeline with hit
    /// direction 6 (the part by its <c>hit</c> weight alone), armour and toughness, the global damage multiplier applied once more there
    /// (<b>Observed</b>, so bolts scale with its square). No block, no dodge. The victim takes "hit taken" XP; the shooter gains none for a hit. A
    /// heavy hit staggers as a melee one does. False, nothing done, when a code mod's hit filter cancels it (<see cref="ICombatHitFilter"/>): the
    /// bolt flies on past the victim. Meitou: a bolt of a listed ammunition (<see cref="Projectile.Ammo"/>) scales the bleed by its multiplier.
    /// </summary>
    internal bool BoltHit(World world, in Projectile p, int v, bool intended)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var dc = table.Cold(v);
        if (dc is null || dc.Medical is null || dc.Race is null) return true;

        var packet = p.Ammo is { } ammo
            ? new DamagePacket(0, 0, p.Damage, 0, RangedFormulas.BoltBleed * ammo.BleedMult, 0)
            : new DamagePacket(0, 0, p.Damage, 0, RangedFormulas.BoltBleed, 0);
        var shooter = new CharacterId(p.Shooter, p.ShooterGeneration);
        if (!world.CombatHitFilters.Pass(world, CombatHitSource.Projectile, shooter, table.IdOf(v), p.Id, -1, intended, ref packet)) return false;

        int now = (int)world.Tick;
        ref var d = ref _write[v];
        var ctx = MakeContext(world, v, dc);
        var events = _hitEvents;
        events.Clear();
        float toughness = dc.Stats?.ScaledToughness ?? 0;
        var armour = world.ArmourFilters.Pieces(world, CombatHitSource.Projectile, table.IdOf(v), dc.Fighter);
        var cover = new BoltCover(world.Seed, Rng.Key(table.IdOf(v)), p.Id);
        bool observe = world.WantsCombatHits;
        bool wasAlive = observe && !dc.Medical.Dead, wasIncapacitated = observe && dc.Medical.Incapacitated;
        Bodies.HealthObservers.Before(world, v);
        var (part, damage, absorbed, _) = p.ShooterIsPlayer && world.Players.OfCharacter(p.ShooterFaction, true) is { OnePunch: true }
            ? HitResolver.LandLethal(dc.Medical, ctx, DebugCheats.OnePunchDamage, false, true, events)
            : HitResolver.LandDetailed(dc.Medical, ctx, packet, armour, cover, toughness, false, true, _combat, events);
        Bodies.HealthObservers.After(world, v, Bodies.HealthChangeKind.Hit);
        FloatHit(world, v, dc, p.ShooterIsPlayer, p.ShooterFaction, part, damage, absorbed);
        Sound(world, SoundKind.BoltHit, v, p.Shooter, prev[v].Position, armoured: absorbed.Cut + absorbed.Blunt + absorbed.Pierce > 0, robot: false);
        Splash(world, v, dc, new Vector2(p.Direction.X, p.Direction.Z), damage.Cut + damage.Blunt + damage.Pierce);

        StickBolt(world, p, v, dc, part);
        d.Taken++;
        d.HitTick = now;
        d.HitPart = part;
        d.HitHeavy = false;

        // From behind: the bolt flies the way the victim faces.
        d.HitBehind = p.Direction.X * StrictMathF.Sin(prev[v].Yaw) + p.Direction.Z * StrictMathF.Cos(prev[v].Yaw) > 0;
        var (knockout, death) = HitEvents(world, v, dc, dc.Medical, dc.Race, part, events, shooter);
        if (ShackledKnockOut(world, p.Shooter, p.Id, -1, v, dc, dc.Medical, ctx)) knockout = true;
        if (knockout || death) Knockdown(world, v, dc, new Vector2(p.Direction.X, p.Direction.Z), damage.Cut + damage.Blunt + damage.Pierce, part);

        float dealt = damage.Cut + damage.Blunt + damage.Pierce + damage.ExtraStun;
        BoltReaction(world, ref d, v, dc, dc.Medical, p, damage, toughness, death, now);
        if (dc.Stats is { } vs && dc.Fighter is { } vf)
        {
            _xp.Combat(vs, dc.Race, new CombatXp(XpEvent.HitTaken, vf.Unarmed, StatsEnumerated.None, p.ShooterSkill, StrengthFactor(dc, vf))
            {
                OwnSkill = DefenceRating(world, v, dc, vf, guard: false),
                DamageTaken = dealt,
                Opponents = FightersAt(world, v),
            });
            if (vf.Unarmed && dc.Race is not null) DodgeXp(world, v, dc, p.ShooterSkill, dodged: false);   // stat-set kind 5 (FUN_1408c6980 event 4)
        }

        BoltShooterEffects(world, p, v, dc, dc.Medical, intended, death);
        if (Settings.RecordLog)
        {
            _log.Add(new CombatLogEntry(now, p.Shooter, v, 0, BlowOutcome.Hit, part, damage.Cut, damage.Blunt, damage.Pierce,
                damage.ExtraStun, knockout, death)
            {
                Ranged = true,
                Intended = intended,
            });
        }

        if (observe && part >= 0)
        {
            world.ObserveCombatHit(new CombatHit(world.Tick, CombatHitSource.Projectile, shooter, table.IdOf(v),
                p.Id, -1, part, damage, absorbed, prev[v].Position, p.Direction, prev[v].Yaw,
                -1, false, intended, wasAlive, wasIncapacitated));
        }

        bool newlyDown = (!wasIncapacitated && dc.Medical.Incapacitated) || (wasAlive && death);
        world.Players.BossClaims.RecordHit(world, p.ShooterFaction, table.IdOf(v), dealt, newlyDown);
        if (newlyDown && p.ShooterIsPlayer && dc.IsPlayer) world.Players.Wars.RecordCasualty(world, p.ShooterFaction, dc.Faction);

        if (death) DeathObservers.Report(world, v, shooter, DeathSite.Bolt);
        return true;
    }

    /// <summary>
    /// The victim's reaction to a bolt: down (its swing and reaction cut off, the down sound), or staggered by a heavy one.
    /// </summary>
    void BoltReaction(World world, ref CombatSlot d, int v, CharacterCold dc, MedicalState medical, in Projectile p,
        in HitDamage damage, float toughness,
        bool death, int now)
    {
        if (medical.Incapacitated)
        {
            d.Down = true;
            d.AttackTech = -1;
            d.CancelTick = now;
            d.NextBlow = 0;
            d.ReactTech = -1;
            d.ClearHeldBlock();
            Sound(world, SoundKind.Down, v, p.Shooter, world.Characters.Previous[v].Position, fatal: death);
        }
        else
        {
            // takeBoltHit (0x140439ecf..0x140439ee4, Verified) calls full Character::_startStumble, applying light staggers on sub-threshold hits too.
            float stagger = damage.Cut + damage.Blunt + damage.Pierce + damage.ExtraStun;
            float threshold = DamageFormulas.StumbleThreshold(toughness, _combat);
            var kind = ReactionOf(world, new BlowReactionAsk(world.Tick, CombatHitSource.Projectile, new CharacterId(p.Shooter, p.ShooterGeneration),
                world.Characters.IdOf(v), p.Id, -1, damage, stagger, threshold,
                stagger > threshold ? BlowReactionKind.Heavy : BlowReactionKind.Light));
            if (kind != BlowReactionKind.None)
                Stagger(world, ref d, v, dc, kind == BlowReactionKind.Heavy, now, (ulong)(uint)p.Id ^ 0x424F4C54UL, bolt: true);
        }
    }

    /// <summary>
    /// What a bolt hit means for a shooter that still lives: when it was meant for the victim, a landed hit, an NPC shooter's renewed Assault and the
    /// victim's alarm, replan and broken-off conversation; the relation events; then a unique's death and the Luckyren burst.
    /// </summary>
    void BoltShooterEffects(World world, in Projectile p, int v, CharacterCold dc, MedicalState medical, bool intended, bool death)
    {
        var prev = world.Characters.Previous;
        bool shooterAlive = p.Shooter < prev.Length && prev[p.Shooter].Alive && prev[p.Shooter].Generation == p.ShooterGeneration;
        if (shooterAlive && intended) _write[p.Shooter].Landed++;

        // No police-hit rule: the original's bolt hit (FUN_140439c90) does not call the hit outcome FUN_140665fa0 that holds it, nor the crime
        // setter directly (docs/game/economy.md "Hitting the police"), so a stray bolt from a guard does not make its victim the culprit. An NPC
        // shooter's aimed hit still renews its Assault, as its landed blow does (CrimeSystem.Hit; an engine choice).
        if (shooterAlive && intended && world.Characters.Cold(p.Shooter) is { IsPlayer: false })
            Crimes?.Assault(world, p.Shooter, v);

        // Meitou (TurretAssault): a player gunner's turret harpoon is an assault, as Attack Unprovoked is; the original books none.
        if (shooterAlive && intended && p.Turret && p.ShooterIsPlayer && TurretAssault)
            Crimes?.Assault(world, p.Shooter, v, VictimFighting(world.Characters, world.Characters.IdOf(v)));

        // Only a bolt that struck the one it was shot at (FUN_140439c90's last argument, the harpoon's +0x80: the body struck is the target): a stray
        // bolt gives its victim no attacker.
        if (shooterAlive && intended && !medical.Incapacitated)
        {
            // the victim senses the shooter, with the alarm flag (FUN_140999d50 tests melee +0x130 alone, so a shooter replans too)
            var victimId = world.Characters.IdOf(v);
            bool fightOff = FightOff(world.Characters, victimId, dc, ranged: true);
            world.SystemOf<AggroSystem>()?.Alarm(world, victimId, world.Characters.IdOf(p.Shooter));
            HitReplan(dc, world.Tick, fightOff);
            BasherReplans(world, v, dc);
            if (fightOff && !CharacterFacts.GettingUp(dc, world.Tick) && dc.Bashing is null
                    && dc.Ai?.Goal?.Task.Type != Meitou.Data.Gameplay.Ai.TaskType.AssaultFortificationsPreferGates)
                RetaliationSystem.FightOffAttacked(world, v, p.Shooter);
        }

        // The bolt hit's relation events (FUN_140439c90: none without a shooter; a bolt that was not meant for the victim is a minor knock-out and
        // no hit).
        if (death && shooterAlive) medical.DeathCharged = true;
        if (shooterAlive) Deeds?.Blow(world, p.Shooter, v, medical.Incapacitated, death, bolt: true, aimed: intended);
        if (death && world.Uniques.RecordOf(world.Characters.IdOf(v)) is { } unique)
            world.Uniques.Died(unique, p.ShooterIsPlayer, dc.Faction, p.ShooterFaction);
        if (death && world.Luckyren) dc.Burst = new Vector2(p.Direction.X, p.Direction.Z);
    }

    /// <summary>
    /// The shooter of <paramref name="p"/>, while it lives, gains friendly-fire XP for a friend passed or hit.
    /// </summary>
    internal void ShooterXp(CharacterTable table, in Projectile p, float amount)
    {
        var state = table.Previous;
        if (p.Shooter >= state.Length || !state[p.Shooter].Alive || state[p.Shooter].Generation != p.ShooterGeneration) return;

        if (table.Cold(p.Shooter) is { Stats: { } stats, Race: { } race })
            _xp.Continuous(stats, race, StatsEnumerated.FriendlyFire, 1, amount, ExperienceSource.Ranged);
    }

    #endregion

    #region Animation and panel

    /// <summary>
    /// What a character's crossbow is doing for its animation (the last finished tick): reloading (the progress of the reload), aiming (the steady
    /// time held), or just shot (for <see cref="ShotSeconds"/> after a shot); null when it is not fighting with the crossbow, is down, or is
    /// stumbling (so a hit reaction is not cut short by the ranged pose).
    /// </summary>
    public (RangedPose Pose, float Progress)? RangedPoseOf(CharacterId id, long tick, float tickSeconds)
    {
        var s = StateOf(id);
        if (!s.Ranged || s.Down || tick < s.StunUntil) return null;

        if (s.RangedState == (byte)RangedStates.Reloading && s.ReloadTime > 0)
            return (RangedPose.Reload, Math.Clamp(1 - s.ReloadLeft / s.ReloadTime, 0, 1));

        if (s.ShotTick > 0 && (tick - s.ShotTick) * tickSeconds < ShotSeconds)
            return (RangedPose.Shot, Math.Clamp((tick - s.ShotTick) * tickSeconds / ShotSeconds, 0, 1));

        if (s.RangedState == (byte)RangedStates.Aiming) return (RangedPose.Aim, Math.Clamp(1 - s.Steady / RangedFormulas.SteadyAim, 0, 1));

        return null;
    }

    /// <summary>
    /// The ranged controller's State line (<c>FUN_140438640</c>, shown while <c>Character::isInCombatMode(0, 1)</c> holds,
    /// <see cref="IsInCombatMode"/>): the gun of the turret the character mans, else its crossbow; null otherwise.
    /// </summary>
    public RangedLineView? RangedLineOf(World world, CharacterId id, CharacterCold cold)
    {
        if (!IsInCombatMode(world.Characters, id, cold, false, true)) return null;

        if (cold.Gunning is { } key && _turretManning.TryGet(key, out var t))
        {
            bool noPower = t.Gun.IsConsumer && world.Machines.Find(key) is not { HasPower: true };
            float share = t.Reloading && t.ReloadTime > 0 ? t.ReloadLeft / t.ReloadTime : 0;
            return new(t.Reloading, t.Loaded, Math.Max(t.Gun.Gun.NumShots, 1), share, noPower);
        }

        var s = StateOf(id);
        if (cold.Fighter?.Crossbow is not { } x) return null;

        // The controller's reloading flag (+0x80, FUN_140437ce0) is set only while a reload runs: a dry crossbow stays at Aiming.
        bool reloading = s.RangedState == (byte)RangedStates.Reloading && s.ReloadLeft > 0;
        return new(reloading, s.Loaded, x.NumShots, reloading && s.ReloadTime > 0 ? s.ReloadLeft / s.ReloadTime : 0, false);
    }

    #endregion
}

/// <summary>
/// The ranged controller's State line numbers (<see cref="CombatSystem.RangedLineOf"/>): reloading (else aiming), the gun's loaded and full shots
/// (gun <c>+0x20</c>, <c>+0x1c</c>), the share of the running reload still to go (1 - gun <c>+0xe0</c>, the done share) and a powered gun
/// without power.
/// </summary>
public readonly record struct RangedLineView(bool Reloading, int Loaded, int Shots, float ReloadLeft, bool NoPower);

/// <summary>
/// The crossbow pose the animation shows (engine choice of clips: docs/simulation.md "Combat", ranged).
/// </summary>
public enum RangedPose : byte
{
    /// <summary>
    /// Aiming (the aim clip's first half).
    /// </summary>
    Aim,
    /// <summary>
    /// Just shot (the aim clip's second half, for <see cref="CombatSystem.ShotSeconds"/>).
    /// </summary>
    Shot,
    /// <summary>
    /// Reloading.
    /// </summary>
    Reload,
}
