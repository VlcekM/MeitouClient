using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Combat;

/// <summary>
/// A blow's attack zone (<c>attackImpactCheck</c>): the characters a swing hits besides its target.
/// </summary>
public sealed partial class CombatSystem
{
    /// <summary>
    /// The most characters a blow's zone holds (FUN_1407862e0's limit of 20).
    /// </summary>
    internal const int ZoneCapacity = 20;

    /// <summary>
    /// Kept for binary compatibility; melee attack zones query characters only and no longer emit this effect (<see cref="Strike"/>).
    /// </summary>
    public const int ZoneBuildingsEffect = 4;

    /// <summary>
    /// The characters a zone scan found, nearest first (<see cref="ZoneCapacity"/> at most).
    /// </summary>
    [InlineArray(ZoneCapacity)]
    internal struct ZoneSlots
    {
        /// <summary>
        /// The first slot (the inline array's element).
        /// </summary>
        int _first;
    }

    /// <summary>
    /// The keys <see cref="ZoneSlots"/> is sorted by (the target -1, else the squared distance from the attacker), kept on the stack.
    /// </summary>
    [InlineArray(ZoneCapacity)]
    struct ZoneKeys
    {
        /// <summary>
        /// The first key (the inline array's element).
        /// </summary>
        float _first;
    }

    /// <summary>
    /// The state of <see cref="Scan"/>'s grid query: the attacker's side, the zone and the characters found.
    /// </summary>
    struct ZoneScan
    {
        /// <summary>
        /// The characters the query reads.
        /// </summary>
        public CharacterTable Table;
        /// <summary>
        /// The last tick's fight states (the down test).
        /// </summary>
        public CombatSlot[] Read;
        /// <summary>
        /// The faction relations; null: no slave or enemy test.
        /// </summary>
        public FactionRelations? Relations;
        /// <summary>
        /// The world.
        /// </summary>
        public World World;
        /// <summary>
        /// The squads' memory; null: the factions alone decide the enemy test.
        /// </summary>
        public Dialogue.SquadMemory? Memory;
        /// <summary>
        /// The attacker.
        /// </summary>
        public CharacterCold Cold;
        /// <summary>
        /// The attacker's slot, its target's, faction and squad, and how many characters are found.
        /// </summary>
        public int Self, Target, Faction, Squad, Count;
        /// <summary>
        /// Whether the attacker's zone takes slaves that are not its allies (an attacker neither of the player's faction nor anti-slavery).
        /// </summary>
        public bool HitsSlaves;
        /// <summary>
        /// The zone's start, centre and heading (X/Z).
        /// </summary>
        public Vector2 From, Centre, Forward;
        /// <summary>
        /// The attacker's feet height, the zone's half width, the half height test and the half depth.
        /// </summary>
        public float Y, Half, High, Deep;
        /// <summary>
        /// The characters found, in key order.
        /// </summary>
        public ZoneSlots Slots;
        /// <summary>
        /// The keys of <see cref="Slots"/>.
        /// </summary>
        public ZoneKeys Keys;
    }

    /// <summary>
    /// A blow's attack zone on the ground: the box's centre and heading (X/Z), half width, half depth, the attacker's feet height and the half
    /// height test.
    /// </summary>
    internal readonly record struct Zone(Vector2 From, Vector2 Centre, Vector2 Forward, float Half, float Deep, float Y, float High);

    /// <summary>
    /// The characters each fighter's attack zone held when it last looked, double-buffered.
    /// </summary>
    readonly AttackZoneLists _zones = new();

    #region Attack zone

    /// <summary>
    /// Builds fighter <paramref name="i"/>'s attack zone list for blow <paramref name="blow"/> along the heading <paramref name="forward"/> (its own
    /// slot of the write buffer: partition-safe).
    /// </summary>
    void RecordZone(World world, int i, in CombatSlot s, CharacterCold cold, CombatTechnique tech, int blow, Vector2 forward)
    {
        var scan = Scan(world, i, s, cold, tech, blow, forward);
        _zones.Keep(i, in scan.Slots, scan.Count);
    }

    /// <summary>
    /// Emits blow <paramref name="blow"/> of fighter <paramref name="i"/>'s attack to everyone in its attack zone (<b>Verified</b>,
    /// <c>calculateTargetsInAttackZone</c> FUN_1406087a0 and <c>attackImpactCheck</c> FUN_14060a2f0, docs/game/combat.md "Attack zone"), at most the
    /// technique's <c>max simultaneous hits</c>; nobody in it is a whiff and the swing keeps its 0.5 s pause. The zone is a box ahead along the
    /// heading, k the fighter's size, s = lerp(k, 0.45, 1), r its footprint, L its weapon's length: its centre (L / 4 + r + max(0, attack distance −
    /// the distance moved since the swing started)) s ahead, half-extents (r + 0.5, 25, L / 2) s, or (13, 8, L / 2) s for a left or right cut; then h
    /// = max(0, (offset − k r) / 2) moves the centre back by h and deepens it by h. In it: a body not knocked out that is the fighter's target or an
    /// enemy that is not an ally. Engine readings: a body counts when its footprint circle (size-scaled) meets the box, the height test is the box's
    /// half-height plus 9 from the fighter's feet, and the order is the target first, then by distance (the original's is the physics query's).
    /// </summary>
    void Strike(World world, int i, in CombatSlot s, CharacterCold cold, CombatTechnique tech, int blow, EffectBuffer effects)
    {
        var scan = Scan(world, i, s, cold, tech, blow, HeadingOf(world.Characters.Previous[i].Yaw));
        _zones.Keep(i, in scan.Slots, scan.Count);
        int hits = Math.Min(scan.Count, Math.Max(1, tech.MaxSimultaneousHits));
        for (int n = 0; n < hits; n++)
            effects.Emit(i, scan.Slots[n], BlowEffect, s.AttackSeq, new Vector3(s.AttackTech, 0, 0), blow);

        // calculateTargetsInAttackZone (FUN_1406087a0) calls the overlap query FUN_1407862e0 with type 1 (characters only, dynamic shapes), so its
        // type 0 (building) branch is never reached and stray melee blows never damage doors or walls; only Task_BashDoor (LockSystem) does.
    }

    /// <summary>
    /// The characters in blow <paramref name="blow"/>'s attack zone along <paramref name="forward"/>, in the list's order (<see cref="Strike"/>).
    /// </summary>
    ZoneScan Scan(World world, int i, in CombatSlot s, CharacterCold cold, CombatTechnique tech, int blow, Vector2 forward)
    {
        var zone = ZoneOf(world, i, s, cold, tech, blow, forward);
        var scan = new ZoneScan
        {
            Table = world.Characters,
            Read = _read,
            Relations = Relations,
            World = world,
            Memory = Memory,
            Cold = cold,
            Self = i,
            Target = s.TargetSlot,
            Faction = cold.Faction,
            Squad = cold.SquadId,
            From = zone.From,
            Centre = zone.Centre,
            Forward = zone.Forward,
            Y = zone.Y,
            Half = zone.Half,
            High = zone.High,
            Deep = zone.Deep,
            HitsSlaves = Relations is { } rel && rel.Knows(cold.Faction) && cold.Faction != rel.PlayerFaction
                && world.Players.Of(cold.Faction) is null && !rel.Record(cold.Faction).AntiSlavery,
        };
        world.Grid.Query(scan.Centre.X, scan.Centre.Y, zone.Deep + scan.Half + RangedTuning.MaxBodyRadius, ref scan, static (int c, ref ZoneScan z) =>
        {
            if (c == z.Self || z.Count == ZoneCapacity) return;

            var state = z.Table.Previous;
            // calculateTargetsInAttackZone (0x140608d1e -> 0x1405c9df0) tests isLiterallyUnconsciousNotPretending: PlayingDead characters can still
            // be cleaved by melee swings.
            if (!state[c].Alive
                || z.Table.Cold(c) is not { Medical: { Dead: false } med, CarriedBy.IsNone: true, IsImprisoned: false } tc
                || med.Unconscious && !med.PlayingDead) return;

            if (c != z.Target)
            {
                if (tc.Faction == z.Faction || z.Squad >= 0 && tc.SquadId == z.Squad) return;

                // An enemy by the character's test (its squad's temporary enemies too, so a fight with a faction that is not hostile sweeps
                // everyone in it); a slave (slave state 1) that is not its ally is in it for an attacker neither of the player's faction nor
                // anti-slavery.
                if (!Bodies.CharacterFacts.RegardsEnemy(z.World, z.Memory, z.Relations, z.Self, z.Cold, c, tc, disguise: true)
                    && !(z.Relations is { } relations && z.HitsSlaves && tc.SlaveState == 1 && !relations.IsAlly(z.Faction, tc.Faction))) return;
            }

            var q = state[c].Position;
            if (MathF.Abs(q.Y - z.Y) > z.High) return;

            var d = new Vector2(q.X, q.Z) - z.Centre;
            float along = MathF.Abs(Vector2.Dot(d, z.Forward));
            float across = MathF.Abs(d.X * z.Forward.Y - d.Y * z.Forward.X);
            float ex = MathF.Max(0, across - z.Half);
            float ez = MathF.Max(0, along - z.Deep);
            float radius = CombatTuning.Footprint(tc) * tc.Medical.ScaleK;
            if (ex * ex + ez * ez > radius * radius) return;

            // Kept sorted: the target first, then the nearest, then the lower slot.
            float key = c == z.Target ? -1 : Vector2.DistanceSquared(new Vector2(q.X, q.Z), z.From);
            int at = z.Count++;
            while (at > 0 && (z.Keys[at - 1] > key || z.Keys[at - 1] == key && z.Slots[at - 1] > c))
            {
                z.Keys[at] = z.Keys[at - 1];
                z.Slots[at] = z.Slots[at - 1];
                at--;
            }

            z.Keys[at] = key;
            z.Slots[at] = c;
        });
        return scan;
    }

    /// <summary>
    /// The unit heading (X/Z) of <paramref name="yaw"/>.
    /// </summary>
    static Vector2 HeadingOf(float yaw) => new(StrictMathF.Sin(yaw), StrictMathF.Cos(yaw));

    /// <summary>
    /// The attack zone of blow <paramref name="blow"/> (<see cref="Strike"/>) along <paramref name="forward"/>, from the last tick's positions, so
    /// the act and the apply see the same box.
    /// </summary>
    static Zone ZoneOf(World world, int i, in CombatSlot s, CharacterCold cold, CombatTechnique tech, int blow, Vector2 forward)
    {
        var prev = world.Characters.Previous;
        var p = prev[i].Position;
        var from = new Vector2(p.X, p.Z);
        float k = cold.Medical!.ScaleK;
        float scale = WeaponStats.Lerp(k, 0.45f, 1);
        float r = CombatTuning.Footprint(cold);
        float length = cold.Fighter!.WeaponLength;
        float moved = Vector3.Distance(p, s.AttackFrom);
        float ahead = (length * 0.25f + r + MathF.Max(-1, tech.AttackDistance - moved)) * scale;
        bool sweep = tech.DirectionOf(blow) is 2 or 3;   // CUT_LEFT, CUT_RIGHT
        float deep = length * 0.5f * scale;
        float back = MathF.Max(0, (ahead - k * r) * 0.5f);
        ahead -= back;
        deep += back;

        return new Zone(
            from,
            from + forward * ahead,
            forward,
            (sweep ? 13 : r + 0.5f) * scale,
            deep,
            p.Y,
            (sweep ? 8 : 25) * scale + 9);
    }

    #endregion

    #region Buildings

    /// <summary>
    /// Kept for binary compatibility; melee attack zones query characters only (<see cref="Strike"/>).
    /// </summary>
    public Construction.ConstructionSystem? Construction { get; set; }

    /// <summary>
    /// The lock system, used to check whether a closed door blocks melee threats and ranged fire.
    /// </summary>
    public Locks.LockSystem? Locks { get; set; }

    /// <summary>
    /// A blow on a wall building (<c>WallBuilding</c> damage, docs/game/buildings-production.md): <paramref name="f"/> = 2 blunt + 0.5 cut of the
    /// attacker's packet; clamp(f / 2, 10, 60) x 0.003 off the progress of the wall line (an attached piece's parent), destroyed at 0 with the
    /// wall-broken sound at <paramref name="attacker"/>. Called by the bashers' swings (Smashing, 272).
    /// </summary>
    internal static bool StrikeWall(World world, Construction.BuildSite wall, float f, int attacker)
    {
        var line = wall.WallParent is { } parent && world.Buildings.Find(parent) is { } p ? p : wall;
        if (line.Destroyed || world.Offline.Frozen(line.Owner)
                || attacker >= 0 && world.Characters.Cold(attacker) is { IsPlayer: false } && world.Offline.BreakInBlocked(line.Owner))
            return line.Destroyed;

        line.Progress -= Math.Clamp(f * 0.5f, 10, 60) * 0.003f;
        if (line.Progress <= 0)
        {
            line.Progress = 0;
            line.Destroyed = true;
            world.EmitSound(SoundKind.WallBroken, attacker, line.Position);
            world.Buildings.ChangedSite(line);
            return true;
        }

        world.Buildings.Touch();
        return false;
    }

    #endregion
}
