using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation.Aggro;

/// <summary>
/// Settings of the <see cref="AggroSystem"/> (docs/simulation.md "Hostility and relations"; the original's figures in docs/game/perception.md).
/// </summary>
public sealed record AggroSettings
{
    /// <summary>
    /// A character looks round once every this many ticks (staggered by slot: slot s on the ticks where tick % n == s % n). Engine choice: the
    /// original updates the senses of 8 characters per frame in turn (docs/game/perception.md "Update rate").
    /// </summary>
    public int ScanEveryTicks { get; init; } = 15;
    /// <summary>
    /// How far an NPC sees, in world units (dm), before the race's <c>vision range mult</c>: the original's outdoor range (1500,
    /// <c>FUN_140851bc0</c>, Verified), in full daylight; straight ahead only, the view cone shortens it to the side
    /// (<see cref="AggroSystem.Visibility"/>).
    /// </summary>
    public float SightRange { get; init; } = AggroSystem.OutdoorSight;
    /// <summary>
    /// Keep a <see cref="AggroSystem.Log"/> of every fight an NPC's combat goal started (the host prints it; tests read it).
    /// </summary>
    public bool RecordLog { get; init; }
    /// <summary>
    /// Characters attack on sight, and NPCs give chases up and go back to their routine after a fight (false: the look keeps only the senses, for
    /// worlds that script their fights: the sandbox, the duel, the battle).
    /// </summary>
    public bool AttackOnSight { get; init; } = true;
}

/// <summary>
/// A fight an NPC's combat goal started (<see cref="AggroSystem.GoalFight"/>): who attacks whom, the factions and the distance.
/// </summary>
public readonly record struct AggroEntry(long Tick, CharacterId Attacker, CharacterId Target, int AttackerFaction, int TargetFaction, float Distance);

/// <summary>
/// The senses and the attack-on-sight finders (an <b>engine stand-in</b> for the original's <c>SensoryData</c> and the attack goals' finders,
/// docs/game/perception.md "Senses"):
/// <list type="bullet">
/// <item><b>Look</b> (<c>Act</c>, parallel, own slot, reading the last tick's positions through the <see cref="SpatialGrid"/>): every living
/// character on its turn (one in <see cref="AggroSettings.ScanEveryTicks"/>, by slot) senses who it sees (<see cref="SightMap.Sees"/>: places, light
/// and its range R = <see cref="AggroSettings.SightRange"/> x its race's <c>vision range mult</c> times the view-cone factor of
/// <see cref="Visibility"/>) or hears, and keeps the entries, tags, counts and threats. An NPC with a mind that senses a new enemy emits one effect
/// at it (a replan trigger); a player character with the attacking-enemies job or on Hold picks the best enemy by the target score
/// (<see cref="Pick"/>).</item>
/// <item><b>Decide</b> (<c>Apply</c>, serial commit order): an NPC with a mind, and its squad mates within twice their own range R of the target, are
/// asked to think at the next tick (<see cref="Ai.AiMind.Replan"/>): their combat goals
/// decide in the chooser (<see cref="FindFoe"/>). An NPC without a mind starts no fight on sight. The player's characters look the same way,
/// with the attacking-enemies job (<see cref="HuntsEnemies"/>) or on Hold each look that finds an enemy asks again: Hold's goal 16 and the job
/// (<see cref="AttackJob"/>) take it; they have no leash, and after a job's fight go back to following or stand idle.</item>
/// <item><b>Chase give-up and stand down</b> (<c>SlowWorld</c>, serial, every tick): an NPC running after its target
/// (<see cref="CharacterCold.CombatRunning"/>) senses that target on its look cadence (<c>Act</c>) and gives it up by the original's <c>ChaseMode</c>
/// rule (<see cref="GiveUpGateSeconds"/>, <see cref="GiveUpSenseSeconds"/>, <see cref="GiveUpReach"/>). When its fight is over (target down, or
/// stopped) it goes back to what it did before (wander or follow; a go-to becomes idle, which the roaming squads order again).</item>
/// </list>
/// The live relation table is hashed here once a deed has changed it (<see cref="FactionRelations.Changes"/>).
/// </summary>
public sealed class AggroSystem(FactionRelations relations, AggroSettings? settings = null) : ITickSystem, IStateHashed, IDecisionOwner
{
    #region Slots and wiring

    /// <summary>
    /// A character's state in this system, by slot: its generation, the chase and routine it goes back to, its senses, meters and hearing.
    /// </summary>
    struct Slot
    {
        /// <summary>
        /// The generation of the slot's character (-1: none).
        /// </summary>
        public int Generation;
        /// <summary>
        /// Its attack task was seen by the last <see cref="SlowWorld"/> (its fight is watched for its end).
        /// </summary>
        public bool Tracked;
        /// <summary>
        /// The routine to go back to after a fight (<see cref="NoTask"/>: none yet).
        /// </summary>
        public byte Task;
        /// <summary>
        /// The tick the running chase began (-1: none).
        /// </summary>
        public long ChaseStart;
        /// <summary>
        /// The character's senses (null until its first look or forced sense); written by its own partition only, or by <see cref="Force"/> in a
        /// serial phase.
        /// </summary>
        public SenseBlock? Senses;
        /// <summary>
        /// The looker's spot meters on sneaking characters, in target slot order (null: none); written by its own partition only.
        /// </summary>
        public List<Spot>? Spots;
        /// <summary>
        /// The listener's hearing cooldowns and alarms, in target slot order (null: none); written by its own partition only, or by
        /// <see cref="Alarm"/> in a serial phase.
        /// </summary>
        public HeardPairs? Heard;
        /// <summary>
        /// The characters its last look saw, for its squad's shared sightings (<see cref="SharedSightings.Pass"/>; null: none yet); written by its
        /// own partition only.
        /// </summary>
        public List<CharacterId>? SharedSeen;
    }

    /// <summary>
    /// No routine kept (<see cref="Slot.Task"/>).
    /// </summary>
    const byte NoTask = 0xFF;

    /// <summary>
    /// The slots, by character slot (grown to the table, <see cref="GrowSlots"/>).
    /// </summary>
    Slot[] _slots = [];

    /// <summary>
    /// The slots in use: one past the highest character slot seen, which the state hash covers.
    /// </summary>
    int _size;

    /// <summary>
    /// The tick's census for the looks (<see cref="Sync"/>): the player's characters, the fighters, the sneakers and the factions with an enemy about.
    /// </summary>
    readonly LookCensus _census = new();

    /// <summary>
    /// The player's squads' shared sightings (the original's <c>GroupSense</c>).
    /// </summary>
    readonly SharedSightings _shared = new();

    /// <summary>
    /// <see cref="CharacterTable.LifecycleVersion"/> at the last <see cref="SyncSlots"/> or <see cref="Sync"/> pass (-1: never).
    /// </summary>
    long _syncedLifecycle = -1;

    /// <summary>
    /// The settings (the defaults when none were given).
    /// </summary>
    public AggroSettings Settings { get; } = settings ?? new AggroSettings();

    /// <summary>
    /// The live relation table the looks and finders read.
    /// </summary>
    public FactionRelations Relations { get; } = relations;

    /// <summary>
    /// The fights this system started so far.
    /// </summary>
    public long Started { get; private set; }

    /// <summary>
    /// The fights: the target score and the chase give-up (null: none; the look's goal finders then read the world's combat system).
    /// </summary>
    public CombatSystem? Combat { get; set; }

    /// <summary>
    /// The towns, for 144's home circle (<see cref="FoeFinder.Territory"/>; null: no circle, it attacks on sight).
    /// </summary>
    public PopulationData? Towns { get; set; }

    /// <summary>
    /// The nests' squads, for a nest's 144 circle (<see cref="FoeFinder.Territory"/>; null: none).
    /// </summary>
    public PopulationSystem? Population { get; set; }

    /// <summary>
    /// The squads' memories (the dialogue system's): a squad's short-term TEMP_ENEMY tag on a character of another faction makes it an enemy of every
    /// member whatever the relations say, and TEMP_ALLY unmakes an enemy (<c>FUN_14079c950</c>, docs/game/dialogue.md "Squad memory"). Null:
    /// relations only.
    /// </summary>
    public Dialogue.SquadMemory? Memory { get; set; }

    /// <summary>
    /// Brings the slots and the census up to the table before the looks (<see cref="Sync"/>), and drops the shared sightings of squads gone.
    /// </summary>
    public void Schedule(World world)
    {
        Sync(world);
        _shared.Prune(world);
    }

    /// <summary>
    /// Whether two human factions are on one side (<b>Engine</b>): the same faction, permanent allies by treaty, or temporary coalition mates
    /// (<see cref="FactionRelations.IsTacticalAlly"/>).
    /// </summary>
    bool SameSide(PlayerFaction? a, PlayerFaction? b) => SameSide(Relations, a, b);

    /// <summary>
    /// Whether two human factions are on one side by <paramref name="relations"/>: the same, or allied by treaty or coalition
    /// (<see cref="FactionRelations.IsTacticalAlly"/>); false when either is none. The one rule for who keeps no spot meter on whose sneaker.
    /// </summary>
    internal static bool SameSide(FactionRelations relations, PlayerFaction? a, PlayerFaction? b) =>
        a is not null && b is not null && relations.IsTacticalAlly(a.Index, b.Index);

    /// <summary>
    /// Whether a human player's character looks for its own clan only (<see cref="ServerScaling.ClanKinLooks"/>; a server's world).
    /// </summary>
    static bool ClanKin(World world) => world.Settings.Server is { ClanKinLooks: true };

    /// <summary>
    /// Brings the slots up to the table (a new or gone character's slot starts again) without rebuilding <see cref="_census"/>.
    /// </summary>
    void SyncSlots(CharacterTable table)
    {
        if (_syncedLifecycle == table.LifecycleVersion && _size >= table.HighWater) return;

        int n = table.HighWater;
        GrowSlots(n);
        _size = Math.Max(_size, n);
        var next = table.Next;
        for (int i = 0; i < n; i++)
        {
            int generation = next[i].Alive ? next[i].Generation : -1;
            if (_slots[i].Generation != generation)
                _slots[i] = new Slot { Generation = generation, Task = NoTask, ChaseStart = -1 };
        }

        _syncedLifecycle = table.LifecycleVersion;
    }

    /// <summary>
    /// Brings the slots up to the table (only when the table lifecycle changed) and takes the tick's census from the SoA columns.
    /// </summary>
    void Sync(World world)
    {
        var table = world.Characters;
        int n = table.HighWater;
        GrowSlots(n);
        _size = Math.Max(_size, n);
        if (_syncedLifecycle != table.LifecycleVersion)
        {
            var next = table.Next;
            for (int i = 0; i < n; i++)
            {
                int generation = next[i].Alive ? next[i].Generation : -1;
                if (_slots[i].Generation != generation)
                    _slots[i] = new Slot { Generation = generation, Task = NoTask, ChaseStart = -1 };
            }

            _syncedLifecycle = table.LifecycleVersion;
        }

        _census.FillFromColumns(table, Relations, ClanKin(world));
    }

    /// <summary>
    /// Grows the slots to hold <paramref name="n"/> characters (doubling), the new ones empty.
    /// </summary>
    void GrowSlots(int n)
    {
        if (_slots.Length >= n) return;

        int old = _slots.Length;
        Array.Resize(ref _slots, Math.Max(n, _slots.Length * 2));
        for (int i = old; i < _slots.Length; i++) _slots[i] = new Slot { Generation = -1, Task = NoTask, ChaseStart = -1 };
    }

    /// <summary>
    /// The senses of the character in <paramref name="slot"/> as of its last look (null: none yet). Read after this system's <c>Act</c>, or by a
    /// system whose <c>Act</c> runs before it.
    /// </summary>
    public SenseBlock? SensesOf(int slot) =>
        (uint)slot < (uint)_slots.Length && _slots[slot].Senses is { } b && _slots[slot].Generation >= 0 ? b : null;

    #endregion

    #region Sight and hearing tests

    /// <summary>
    /// The original's vision range outdoors before the race multiplier (<c>FUN_140851bc0</c>: race <c>vision range mult</c> x 1500; 500 flat inside a
    /// building).
    /// </summary>
    public const float OutdoorSight = 1500;

    /// <summary>
    /// The edge of the original's view cone: the cosine of the angle off the facing at which the view factor reaches 0 (about 78.5 degrees;
    /// <c>FUN_140852f70</c>).
    /// </summary>
    public const float ConeEdge = 0.2f;

    /// <summary>
    /// The smallest view factor that counts as seen (<c>FUN_140857b10</c>: above 0.01).
    /// </summary>
    public const float MinVisibility = 0.01f;

    /// <summary>
    /// The noise a moving character makes reaches lerp(speed / max speed, 350, 600) units (<c>FUN_140851d10</c>, Verified constants; clear weather:
    /// the caller applies <see cref="WeatherSystem.NoiseFactor"/>; not sneaking).
    /// </summary>
    public const float NoiseNear = 350, NoiseFar = 600;

    /// <summary>
    /// The chance per check that a character within the noise range is heard when it is not sneaking (<c>FUN_140857500</c>, Verified constant).
    /// </summary>
    public const float HearOdds = 0.75f;

    /// <summary>
    /// Two characters both of the player's side hear each other within this distance, whatever else (<c>FUN_140857500</c> over <c>FUN_140856bc0</c>,
    /// Verified constant).
    /// </summary>
    public const float PlayerHearRange = 1000;

    /// <summary>
    /// The factor on the noise range an awake listener hears (<c>FUN_140857500</c>: x0.5 while StateBroadcast <c>+0xb4</c> is 0, Verified constant).
    /// </summary>
    public const float AwakeHearing = 0.5f;

    /// <summary>
    /// The original's sight test for an NPC looking at a character who is not sneaking or crawling, in full daylight with both lit alike
    /// (<c>FUN_140852f70</c>): the view factor v = (cos a - 0.2) / 0.8, a the angle between the looker's facing and the direction to the target (3D),
    /// and the target is seen when v is above 0.01 and the distance is at most R x v (v x <paramref name="posture"/>: 0.5 for a target crawling or on
    /// the ground, <c>FUN_140852f70</c>). Returns v when seen, else 0. A target at the looker's own position counts as seen straight ahead (an engine
    /// choice).
    /// </summary>
    public static float Visibility(Vector3 eye, float yaw, Vector3 target, float range, float posture = 1) =>
        Visibility(eye, StrictMathF.Sin(yaw), StrictMathF.Cos(yaw), target, range, posture);

    /// <summary>
    /// <see cref="Visibility(Vector3, float, Vector3, float, float)"/> using precomputed <paramref name="sinYaw"/> and <paramref name="cosYaw"/>.
    /// </summary>
    internal static float Visibility(Vector3 eye, float sinYaw, float cosYaw, Vector3 target, float range, float posture = 1)
    {
        var d = target - eye;
        float dist = d.Length();
        if (dist < 1e-3f) return 1;
        if (dist > range) return 0;

        float cos = (sinYaw * d.X + cosYaw * d.Z) / dist;
        float v = (cos - ConeEdge) / (1 - ConeEdge) * posture;
        return v > MinVisibility && dist <= range * v ? v : 0;
    }

    /// <summary>
    /// The sight test for a sneaking target: the view factor v of <see cref="Visibility"/>'s cone, scaled by <see cref="Orders.SneakView"/>, must
    /// reach the distance (d at most R x v'). Returns v' when it does, else 0; in view, the target still has to fill the looker's spot meter
    /// (<see cref="Orders.SpotSeconds"/>).
    /// </summary>
    public static float SneakVisibility(Vector3 eye, float yaw, Vector3 target, float range, float stealth, float posture = 1) =>
        SneakVisibility(eye, StrictMathF.Sin(yaw), StrictMathF.Cos(yaw), target, range, stealth, posture);

    /// <summary>
    /// <see cref="SneakVisibility(Vector3, float, Vector3, float, float, float)"/> using precomputed <paramref name="sinYaw"/> and
    /// <paramref name="cosYaw"/>.
    /// </summary>
    internal static float SneakVisibility(Vector3 eye, float sinYaw, float cosYaw, Vector3 target, float range, float stealth, float posture = 1)
    {
        var d = target - eye;
        float dist = d.Length();
        if (dist < 1e-3f) return 1;
        if (dist > range) return 0;

        float v = Orders.SneakView(((sinYaw * d.X + cosYaw * d.Z) / dist - ConeEdge) / (1 - ConeEdge) * posture, stealth);
        return v > MinVisibility && dist <= range * v ? v : 0;
    }

    /// <summary>
    /// A character's daylight sight range R: <paramref name="sight"/> x its race's <c>vision range mult</c> x the weather's factor
    /// (<see cref="WeatherSystem.SightFactor"/>).
    /// </summary>
    public static float RangeOf(CharacterCold cold, float sight) => sight * (cold.Race?.VisionRangeMult ?? 1) * WeatherSystem.SightFactor(cold);

    /// <summary>
    /// The weather's factor on the noise of the character in <paramref name="slot"/> (<see cref="WeatherSystem.NoiseFactor"/>; 1 without a cold row).
    /// </summary>
    static float Noise(CharacterTable table, int slot) => table.Cold(slot) is { } c ? WeatherSystem.NoiseFactor(c) : 1;

    /// <summary>
    /// How far a character at <paramref name="speed"/> (its top speed <paramref name="maxSpeed"/>) is heard when it does not sneak: 350 at rest (a
    /// fighter standing still is still heard), 600 at full speed. Whether a character is heard at all (moving or in combat mode) is the caller's
    /// test.
    /// </summary>
    public static float NoiseRange(float speed, float maxSpeed)
    {
        float t = maxSpeed > 0 ? Math.Clamp(speed / maxSpeed, 0, 1) : 1;
        return NoiseNear + (NoiseFar - NoiseNear) * t;
    }

    /// <summary>
    /// The original's chance to hear a character at <paramref name="distance"/> with noise range <paramref name="noise"/>: 0.75 x (1 - d^2 / N^2),
    /// rolled each check.
    /// </summary>
    public static float HearChance(float distance, float noise) =>
        noise > 0 && distance < noise ? HearOdds * (1 - distance * distance / (noise * noise)) : 0;

    /// <summary>
    /// Whether <paramref name="listener"/> hears <paramref name="target"/> this look (<c>SensoryData::canHear</c> <c>FUN_140857500</c>,
    /// docs/game/perception.md "Hearing"), asked only when sight failed. Both of the player's side: heard within <see cref="PlayerHearRange"/>,
    /// nothing else. Else a target neither moving nor in combat mode is not heard; the building rules (<see cref="HearPlace"/>) scale the noise
    /// range, halved for an awake listener (the original's StateBroadcast <c>+0xb4</c> 0; a sleeper, <see cref="Carrying.CarrySystem.Asleep"/>, hears
    /// at full range); a sneaking target makes the sneaking noise, any other the ordinary one (350 at rest); in combat mode in the listener's place
    /// and floor any chance is a sure hearing, else <paramref name="roll"/> (the look's hash) is rolled against it, and a sleeper drops what it heard
    /// on a coin flip, then saying <see cref="AlmostWokeUpEvent"/> when the target is a sneaking player-side character (emitted as
    /// <see cref="AlmostWokeEffect"/>). After the building rules a pair checked less than <see cref="HearCooldownSeconds"/> ago gets the last answer
    /// (<paramref name="heard"/>, the listener's own list), and an alarmed pair doubles the chance. <paramref name="stealth"/>: the target's stealth
    /// when it sneaks, else below 0.
    /// </summary>
    static bool Hears(World world, CharacterTable table, int listener, int target, float stealth, ulong roll, EffectBuffer effects,
        ref HeardPairs? heard, out bool xpCheck)
    {
        xpCheck = false;
        ref readonly var me = ref table.Previous[listener];
        ref readonly var other = ref table.Previous[target];
        var tc = table.Cold(target);
        float d2 = Vector3.DistanceSquared(me.Position, other.Position);
        if (world.Players.WithWhom(world, table.Cold(listener)) is { } side && side == world.Players.WithWhom(world, tc))
            return d2 < PlayerHearRange * PlayerHearRange;

        float speed = new Vector2(other.Velocity.X, other.Velocity.Z).Length();
        bool combat = tc is { InCombat: true };
        if (!(speed > 0.01f) && !combat) return false;

        bool sure = false;
        float place = tc is null ? 1 : HearPlace(world, listener, target, me.Position, other.Position, combat, out sure);
        if (!(place > 0)) return false;

        int k = heard?.Find(target, other.Generation) ?? -1;
        var pair = k >= 0 ? heard![k] : new HeardPair { Target = target, Generation = other.Generation, Checked = -1 };
        if (pair.Checked >= 0 && world.Tick - pair.Checked < CooldownTicks(world)) return pair.Heard;

        pair.Checked = world.Tick;

        // The XP step of the check (FUN_1408c7330) is reached by a mover that is not in combat mode, or one staying low or crippled (posture 1 or 2,
        // the heard-ability gate FUN_1406643d0).
        bool xpGate = tc is not null && (speed > 0.01f && !combat || tc.Medical is { Prone: true });
        pair.Heard = Roll(world, table, listener, target, stealth, roll, effects, d2, speed, place, sure, world.Tick < pair.AlarmUntil, xpGate,
            out xpCheck);
        if (k >= 0) heard![k] = pair;
        else (heard ??= new HeardPairs()).Add(pair);

        return pair.Heard;
    }

    /// <summary>
    /// The noise range and the roll of <see cref="Hears"/>, past its gates and cooldown. Every roll that gets to the end of the original's check (a
    /// sure hearing returns before) with <paramref name="xpGate"/> set sets <paramref name="xpCheck"/>: the caller emits a
    /// <see cref="HearingXpEffect"/> (<c>FUN_1408c7330</c>, <see cref="Apply"/>).
    /// </summary>
    static bool Roll(World world, CharacterTable table, int listener, int target, float stealth, ulong roll, EffectBuffer effects, float d2,
        float speed, float place, bool sure, bool alarmed, bool xpGate,
        out bool xpCheck)
    {
        xpCheck = xpGate;
        ref readonly var other = ref table.Previous[target];
        bool asleep = Carrying.CarrySystem.Asleep(table, listener);
        if (!asleep) place *= AwakeHearing;

        float d = MathF.Sqrt(d2);
        float p = stealth >= 0
            ? Orders.SneakHearChance(d, Orders.SneakNoise(stealth, Noise(table, target)) * place, stealth, !asleep)
            : HearChance(d, NoiseRange(speed, other.MaxSpeed) * Noise(table, target) * place);
        if (alarmed) p *= AlarmHearing;
        if (!(p > 0)) return false;

        if (sure)
        {
            xpCheck = false;
            return true;
        }

        if (Rng.Float(roll) >= p) return false;
        if (!asleep || Rng.Float(Rng.Mix(roll + 1)) >= 0.5f) return true;
        if (stealth >= 0 && world.Players.OfCharacter(table.Cold(target)) is not null) effects.Emit(listener, target, AlmostWokeEffect, 0);

        return false;
    }

    /// <summary>
    /// The building rules of the hearing check (<c>SensoryData::canHear</c> <c>FUN_140857500</c> steps 3, 4, 6 and 8, <b>Verified</b>): the factor on
    /// the target's noise range, 0 when it cannot be heard. Inside another building than the listener, or on another floor of the same one, it is
    /// heard only in combat mode; from one building into another never; across floors at most one apart. Another interior halves the range, and again
    /// when the building (the target's, else the listener's) has no open door. <paramref name="sure"/>: in combat mode in the listener's place and on
    /// its floor, heard whenever the chance is above 0. Engine: the floor test skips the original's cavernous-building exception.
    /// </summary>
    static float HearPlace(World world, int listener, int target, Vector3 listenerAt, Vector3 targetAt, bool combat, out bool sure)
    {
        sure = false;
        var sight = world.Sight;
        int a = sight.PlaceOf(listener), b = sight.PlaceOf(target);

        if (a != b)
        {
            if (!combat || a >= 0 && b >= 0) return 0;

            return sight.BuildingOf(b >= 0 ? target : listener) is { } building && !world.Fixtures.HasOpenDoor(building) ? 0.25f : 0.5f;
        }

        // Each character's floor is kept by the sight map (the same last-tick positions): asking the building for both at every pair in a crowd was
        // most of a tick.
        if (a >= 0 && sight.FloorOf(listener, listenerAt) is var fa && sight.FloorOf(target, targetAt) is var fb && fa != fb)
            return combat && Math.Abs(fa - fb) <= 1 ? 1 : 0;

        sure = combat;
        return 1;
    }

    #endregion

    #region Hearing memory

    /// <summary>
    /// How long a listener keeps its last answer on a target before it checks again (<c>FUN_140857500</c>'s per-target time map: 2 s of 1x game time
    /// divided by the game speed). Engine: 2 s of simulated time, the speed not applied.
    /// </summary>
    public const float HearCooldownSeconds = 2;

    /// <summary>
    /// The hearing cooldown in ticks (<see cref="HearCooldownSeconds"/>).
    /// </summary>
    static long CooldownTicks(World world) => (long)MathF.Round(HearCooldownSeconds / world.TickSeconds);

    /// <summary>
    /// How long a pair stays alarmed (<c>FUN_140858f40</c> sets the sense entry's timer to 5 s, Verified) and the factor on the hearing chance
    /// meanwhile (x2, Verified).
    /// </summary>
    public const float AlarmSeconds = 5, AlarmHearing = 2;

    /// <summary>
    /// Drops expired pairs. Keep small buffers for the next hearing check and release larger ones when empty.
    /// </summary>
    static HeardPairs? PruneHeard(HeardPairs heard, World world)
    {
        heard.Prune(world, CooldownTicks(world));

        return heard.Count > 0 || heard.Capacity <= 16 ? heard : null;
    }

    /// <summary>
    /// Alarms <paramref name="listener"/> about <paramref name="target"/> for <see cref="AlarmSeconds"/> (<c>FUN_140858f40</c> with its alarm flag,
    /// which the perceive-and-tag step <c>FUN_1405cb0a0</c> of a massive alarm passes): it hears that target twice as easily meanwhile. Serial phases
    /// only.
    /// </summary>
    public void Alarm(World world, CharacterId listener, CharacterId target)
    {
        var prev = world.Characters.Previous;

        if (listener.Slot >= _slots.Length || _slots[listener.Slot].Generation != listener.Generation || target.Slot >= world.Characters.HighWater
            || prev[target.Slot].Generation != target.Generation)
        {
            return;
        }

        ref var heard = ref _slots[listener.Slot].Heard;
        long until = world.Tick + (long)MathF.Round(AlarmSeconds / world.TickSeconds);
        int k = heard?.Find(target.Slot, target.Generation) ?? -1;
        if (k >= 0) heard![k] = heard[k] with { AlarmUntil = until };
        else (heard ??= new HeardPairs()).Add(new HeardPair { Target = target.Slot, Generation = target.Generation, Checked = -1, AlarmUntil = until });

        Notice(world, listener, target);
    }

    #endregion

    #region Spot meters

    /// <summary>
    /// One spot meter (the original's <c>SensoryData::SpottingPeopleMgr::Spot</c>): it fills by dt / <see cref="Orders.SpotSeconds"/> while the
    /// looker sees the sneaking target, empties by dt / <see cref="Orders.SpotForgetSeconds"/> while it does not, and is dropped at 0. Above 1 the
    /// target counts as seen.
    /// </summary>
    struct Spot
    {
        /// <summary>
        /// The sneaker's slot and generation.
        /// </summary>
        public int Target, Generation;
        /// <summary>
        /// The meter: above 1 the target counts as seen.
        /// </summary>
        public float Value;
    }

    /// <summary>
    /// A sneaking target the looker sees this scan, with its spot time.
    /// </summary>
    readonly record struct Sighting(int Target, int Generation, float Seconds);

    /// <summary>
    /// The worker thread's list of the sneaking targets a look sees (made on its first use).
    /// </summary>
    [ThreadStatic] static List<Sighting>? s_sightings;

    /// <summary>
    /// No sightings: the turn of a looker whose senses only fade (never written).
    /// </summary>
    static readonly List<Sighting> NoSightings = [];

    /// <summary>
    /// Moves a looker's spot meters on by one scan of <paramref name="dt"/> seconds: a seen sneaker's meter fills by dt / its spot time (a new one
    /// starts at 0), the others empty by dt / <see cref="Orders.SpotForgetSeconds"/>; empty meters and gone targets are dropped. Returns the list in
    /// target slot order (null when empty).
    /// </summary>
    static List<Spot>? AdvanceSpots(List<Spot>? spots, List<Sighting> seen, float dt, CharacterTable table)
    {
        spots ??= [];

        foreach (var x in seen)
        {
            int k = spots.FindIndex(p => p.Target == x.Target && p.Generation == x.Generation);
            if (k < 0) spots.Add(new Spot { Target = x.Target, Generation = x.Generation, Value = dt / x.Seconds });
            else spots[k] = spots[k] with { Value = spots[k].Value + dt / x.Seconds };
        }

        for (int k = spots.Count - 1; k >= 0; k--)
        {
            var p = spots[k];

            if (!table.Previous[p.Target].Alive || table.Previous[p.Target].Generation != p.Generation)
            {
                spots.RemoveAt(k);
                continue;
            }

            if (seen.Exists(x => x.Target == p.Target)) continue;

            p.Value -= dt / Orders.SpotForgetSeconds;
            if (p.Value <= 0) spots.RemoveAt(k);
            else spots[k] = p;
        }

        if (spots.Count == 0) return null;

        spots.Sort((a, b) => a.Target.CompareTo(b.Target));
        return spots;
    }

    /// <summary>
    /// Whether the character in slot <paramref name="looker"/> has spotted the sneaker <paramref name="target"/> (its spot meter is full; serial phases).
    /// </summary>
    public bool Spotted(int looker, CharacterId target) => looker < _slots.Length && SpotOf(_slots[looker].Spots, target.Slot, target.Generation) > 1;

    /// <summary>
    /// Whether the sneaker <paramref name="target"/> is unseen (Character +0xe8 = 1, docs/game/perception.md "Spotting a sneaker"): not fighting, and
    /// no looker's spot meter on it is filling or full (red or yellow); serial phases.
    /// </summary>
    public bool Unseen(CharacterTable table, CharacterId target)
    {
        if (table.Cold(target.Slot) is { InCombat: true }) return false;
        for (int k = 0; k < _size && k < _slots.Length; k++)
            if (SpotOf(_slots[k].Spots, target.Slot, target.Generation) > 0) return false;

        return true;
    }

    /// <summary>
    /// The looker's spot meter on <paramref name="slot"/> before this scan (0: none).
    /// </summary>
    static float SpotOf(List<Spot>? spots, int slot, int generation)
    {
        if (spots is null) return 0;
        foreach (var p in spots) if (p.Target == slot && p.Generation == generation) return p.Value;

        return 0;
    }

    /// <summary>
    /// Whether this look already saw the sneaker in <paramref name="slot"/>.
    /// </summary>
    static bool Sighted(List<Sighting> list, int slot)
    {
        foreach (var x in list) if (x.Target == slot) return true;

        return false;
    }

    #endregion

    #region Look

    /// <summary>
    /// One look (or a finder's or a forced sense's read of the senses): the looker, what it reads, and the best target found so far. Filled in
    /// place (<see cref="LookScan"/>, a finder's <see cref="FoeScan"/>) and passed by reference only: never copied.
    /// </summary>
    struct Scan
    {
        /// <summary>
        /// The characters (last tick's positions in <c>Previous</c>).
        /// </summary>
        public CharacterTable Table;
        /// <summary>
        /// The relation table.
        /// </summary>
        public FactionRelations Relations;
        /// <summary>
        /// The world looked at.
        /// </summary>
        public World World;
        /// <summary>
        /// The squads' memories (<see cref="AggroSystem.Memory"/>).
        /// </summary>
        public Dialogue.SquadMemory? Memory;
        /// <summary>
        /// The looker's slot, faction and squad.
        /// </summary>
        public int Self, Faction, Squad;
        /// <summary>
        /// Where the looker stands (last tick).
        /// </summary>
        public Vector3 Eye;
        /// <summary>
        /// The looker's cold row.
        /// </summary>
        public CharacterCold? Cold;
        /// <summary>
        /// The looker is with a human side (<see cref="Player.PlayerRoster.WithHuman"/>), for the tests that ask it of every sensed one.
        /// </summary>
        public bool Human;
        /// <summary>
        /// The looker's faction is one a human plays (<see cref="Player.PlayerRoster.IsPlayed"/>): the squads it fights beside tag it in their memory.
        /// </summary>
        public bool PlayerFaction;
        /// <summary>
        /// The looker's human side (<see cref="Player.PlayerRoster.OfCharacter(CharacterCold?)"/>), or null.
        /// </summary>
        public PlayerFaction? Side;
        /// <summary>
        /// The system looking, for its side rules (<see cref="SameSide"/>).
        /// </summary>
        public AggroSystem Aggro;
        /// <summary>
        /// The farthest the looker can see anyone (<see cref="SightMap.MaxRange"/>).
        /// </summary>
        public float Range;
        /// <summary>
        /// The looker's outdoor sight (race multiplier applied) for the places and lights (<see cref="SightMap.Sees"/>); <see cref="Range"/> is the
        /// farthest it can see anyone.
        /// </summary>
        public float Outdoor;
        /// <summary>
        /// The places, lights and floors of the sight test.
        /// </summary>
        public SightMap Sight;
        /// <summary>
        /// The world seed, the looker's RNG key and the tick, for the hearing rolls.
        /// </summary>
        public ulong Seed, Key, Tick;
        /// <summary>
        /// A campaign squad's assault targets (<see cref="Squad.War"/>; none for others).
        /// </summary>
        public WarTargets War;
        /// <summary>
        /// The towns, for the assault's town test (<see cref="AggroSystem.Towns"/>; null: nobody is in a town).
        /// </summary>
        public PopulationData? Towns;
        /// <summary>
        /// The faction a hired squad works for (<c>Contract_HiredAlly</c> 12, its employer's) or defends (<c>Contract_DefendPlayerBase</c> 15, its
        /// mission town's); -1: none. Its members are never enemies, and seeing one tags it TEMP ALLY in the squad's memory (the contracts' sighting
        /// hooks).
        /// </summary>
        public int Employer;
        /// <summary>
        /// The slot of the character that hired the looker's squad (<see cref="Ai.Blackboard.MissionEmployer"/>); -1: none, or gone. Whoever it
        /// regards as friendly is no enemy of the squad (<see cref="EmployerSide"/>).
        /// </summary>
        public int Hirer;
        /// <summary>
        /// The territorial circle (R2 0: none, -1: contains nobody).
        /// </summary>
        public (Vector2 Centre, float R2) Home;
        /// <summary>
        /// The best target so far (-1: none).
        /// </summary>
        public int Best;
        /// <summary>
        /// The best target's squared distance.
        /// </summary>
        public float BestD2;
        /// <summary>
        /// The best target's score (<see cref="Combat.TargetScore"/>).
        /// </summary>
        public float BestScore;
        /// <summary>
        /// The combat state the score reads (null: hand-built worlds without one, every candidate counts as unfought).
        /// </summary>
        public CombatSystem? Combat;
        /// <summary>
        /// The fights the senses read (threats, who fights whom): <see cref="Combat"/>, else the world's combat system.
        /// </summary>
        public CombatSystem? Fights;
        /// <summary>
        /// The looker: one of the player's, on Hold (and its hold point), crawling, an animal.
        /// </summary>
        public bool Player, Hold, HoldPost, Prone, Animal;
        /// <summary>
        /// The looker's hold point (<see cref="Orders.HoldPointOf"/>).
        /// </summary>
        public Vector3 HoldPoint;
        /// <summary>
        /// The looker's spot meters (read only during the look) and the sneakers it sees this look.
        /// </summary>
        public List<Spot>? Spots;
        /// <summary>
        /// The looker's hearing memory (<see cref="Slot.Heard"/>), written during the look and stored back after it.
        /// </summary>
        public HeardPairs? Heard;
        /// <summary>
        /// The sneakers seen this look (the thread's list; null for a forced sense).
        /// </summary>
        public List<Sighting>? Sightings;
        /// <summary>
        /// The look's effects (null for a forced sense: no roll, meter or hook).
        /// </summary>
        public EffectBuffer? Effects;
        /// <summary>
        /// The looker keeps spot meters this look (it may pick fights, or it is an NPC watching for sneakers): sneakers in view fill them and are
        /// exposed.
        /// </summary>
        public bool Meters;
        /// <summary>
        /// The looker's senses, written by this look.
        /// </summary>
        public SenseBlock Block;
        /// <summary>
        /// The looker's squad when it shares its sightings (<see cref="SharedSightings.Shares"/>; null: it shares none).
        /// </summary>
        public Squad? SharedSquad;
        /// <summary>
        /// The shared sightings (<see cref="AggroSystem._shared"/>), read only during the look.
        /// </summary>
        public SharedSightings Shared;
        /// <summary>
        /// Twice the looker's sight range R (<see cref="SightMap.SightRange"/>): a shared sighting farther than this is not seen.
        /// </summary>
        public float SharedReach;
        /// <summary>
        /// Whether this look ages the squad's set first (<see cref="SharedSightings.Ages"/>): a count of 1 is gone for it.
        /// </summary>
        public bool SharedAges;
        /// <summary>
        /// The characters this look saw, for the squad's set (null: a look that does not feed it, as a finder's read).
        /// </summary>
        public List<CharacterId>? SharedSeen;
        /// <summary>
        /// The looker's own fight target (-1: none).
        /// </summary>
        public int FightTarget;
        /// <summary>
        /// New characters gathered this look (<see cref="GatherCap"/>, <see cref="GatherExtra"/>).
        /// </summary>
        public int Gathered;
        /// <summary>
        /// The player's characters this tick (<see cref="VisitKin"/>); null for a forced sense.
        /// </summary>
        public List<int>? PlayerSlots;
        /// <summary>
        /// How many more of the squad's shared sightings this look may take in (<see cref="ServerScaling.SharedPerLook"/>; no bound in a single player's
        /// world).
        /// </summary>
        public int SharedBudget;
        /// <summary>
        /// <see cref="PlayerSlots"/> are the looker's clan's (<see cref="ServerScaling.ClanKinLooks"/>), visited only within the reach of its senses.
        /// </summary>
        public bool ClanKin;
        /// <summary>
        /// The characters in a fight this tick (<see cref="VisitFighters"/>); null for a forced sense.
        /// </summary>
        public LookCensus? Census;
        /// <summary>
        /// This look also gathers beyond <see cref="GatherNear"/> (<see cref="FarLooks"/>), and the gather is in that far pass.
        /// </summary>
        public bool Far, FarPass;
        /// <summary>
        /// This look works the entries' tags out in full (every <see cref="FarLooks"/>-th look and a forced sense; the fights and the KO and
        /// imprisoned bits are read at every look).
        /// </summary>
        public bool FullTags;
        /// <summary>
        /// Which attack goal's finder takes a candidate (<see cref="FindFoe"/>; the look's attack on sight is 16's).
        /// </summary>
        public FoeFinder Finder;
        /// <summary>
        /// Fights started this tick by target, counted as attackers in the score (<see cref="FindFoe"/> from the AI's serial step; null: none).
        /// </summary>
        public IReadOnlyDictionary<int, int>? Pending;
        /// <summary>
        /// An enemy-tagged character the look gathered as a new entry and kept (-1: none; <see cref="NoteEnemy"/>), the replan trigger of a fighter the
        /// AI runs.
        /// </summary>
        public int NewEnemy;
    }

    /// <summary>
    /// The gather's cap (engine choice; the original's <c>FUN_14085a8d0</c> has none, <b>Verified</b>): up to <see cref="GatherCap"/> +
    /// <see cref="GatherExtra"/> new characters within <see cref="GatherNear"/>, then, while fewer than <see cref="GatherCap"/> were taken, more
    /// within the look's reach.
    /// </summary>
    public const int GatherCap = 40, GatherExtra = 20;

    /// <summary>
    /// The near pass of the gather (<see cref="GatherCap"/>).
    /// </summary>
    public const float GatherNear = 250;

    /// <summary>
    /// A looker that neither may pick a fight nor fights gathers beyond <see cref="GatherNear"/> only every this many looks, and works its entries'
    /// tags out in full as often (engine choice, for the cost of the look in crowds: its entries are sensed at every look, only new far characters
    /// and relation changes wait).
    /// </summary>
    public const int FarLooks = 4;

    /// <summary>
    /// The factor on a home town's radius of the territorial circle (<see cref="Territory"/>).
    /// </summary>
    const float TerritoryScale = 1.3f;

    /// <summary>
    /// The look of every living character on its turn (one in <see cref="AggroSettings.ScanEveryTicks"/>, by slot): its senses (<see cref="Look"/>),
    /// then, for one that may pick a fight, the attack on sight (<see cref="Pick"/>), emitted as a <see cref="SightEffect"/>. Writes only the
    /// looker's own slot.
    /// </summary>
    public void Act(World world, Partition part, EffectBuffer effects)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int every = world.Every(Settings.ScanEveryTicks);

        foreach (int i in world.Awake(part))
        {
            if (i >= _slots.Length || !world.Turn(i, every)) continue;   // its turn (the far cadence, World.Turn)

            if (_slots[i].Heard is { Count: > 0 } heard) _slots[i].Heard = PruneHeard(heard, world);
            if (table.Cold(i) is not { Medical: not null } cold) continue;

            LookOnTurn(world, i, cold, every, effects);
        }
    }

    /// <summary>
    /// One character's look on its turn: its senses (faded, or sensed again and gathered), then its attack on sight or replan trigger, and its spot
    /// meters.
    /// </summary>
    void LookOnTurn(World world, int i, CharacterCold cold, int every, EffectBuffer effects)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;
        byte task = next[i].Task;
        var war = cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { War.IsSet: true } assaulting ? assaulting.War : WarTargets.None;

        // One that could pick a fight now: free, able, of a faction with an enemy about (or at war, or with a TEMP_ENEMY tag of its squad).
        bool looks = Settings.AttackOnSight && !Busy(cold, task)
            && cold is { InCombat: false, Fleeing: false, IsImprisoned: false, SlaveState: not 1, Fighter.CanAttack: true,
                Medical.Incapacitated: false }
            && Relations.Knows(cold.Faction) && (_census.HasEnemy(cold.Faction) || war.IsSet || (Memory?.AnyTempEnemy(cold.SquadId) ?? false));

        // The player's characters attack on sight with the job or Hold's goal (offered to the decision step); an NPC decides by its own goals in
        // the chooser.
        bool targets = looks && cold.IsPlayer && (HuntsEnemies(world, cold) || HoldsGround(cold));
        LookScan(out var scan, world, i, cold, war, MathF.Max(0, RangeOf(cold, Settings.SightRange)), effects);

        // A carried or knocked-out character only lets its senses fade (FUN_1405d00b0 runs FUN_14050c7c0 instead of the AI update when the get-up
        // test FUN_140598c20 fails): no gather, no sighting. One medically awake but lying (playing dead, or its knockout about to end) looks, so
        // the get-up test reads its enemies and allies as a pass counted them (docs/game/ragdolls.md "Playing dead").
        if (Fades(world, i, cold, every))
        {
            Fade(ref scan);
            AgeSpots(world, i, NoSightings, every);
            return;
        }

        // Every awake character (NPC or player) keeps spot meters on the sneakers it sees, not only those it would fight (the original's per-looker
        // SpottingPeopleMgr): they feed the crime witnesses, the stealth knock-out and the sneaker's arrows.
        bool picks = targets || looks && cold.Ai is not null;
        scan.Meters = _census.AnySneakers && (picks || Watches(cold, task) && _census.SneakerWithin(prev[i].Position, scan.Range));
        scan.Sightings!.Clear();
        scan.FullTags = (world.Tick / every + i) % FarLooks == 0;
        scan.Far = picks || cold.InCombat || scan.FullTags;
        if (scan.SharedSquad is not null) (scan.SharedSeen = _slots[i].SharedSeen ??= []).Clear();
        Look(ref scan);
        _slots[i].Heard = scan.Heard;
        if (scan.Block.ThreatRose) effects.Emit(i, i, AlertEffect, 0);

        // The look ages the squad's shared sightings and adds what it saw (FUN_14085a070, FUN_1408593d0), committed serially.
        if (scan.SharedSquad is not null) effects.Emit(i, i, SharedPassEffect, 0);
        AgeSpots(world, i, scan.Sightings!, every);
        if (cold.Medical!.Incapacitated) return;   // lying: senses only, no fight to pick

        if (targets)
        {
            Pick(ref scan);
            if (scan.Best >= 0) effects.Emit(i, scan.Best, SightEffect, MathF.Sqrt(scan.BestD2));
        }

        // An NPC with a mind that senses a new enemy thinks again, and its squad mates with it (the sighting is shared): a replan trigger (engine
        // stand-in), whatever its goals; a fighter only in its own fight (in another, the AI weighs nothing but the run).
        else if (scan.NewEnemy >= 0 && Holds(scan.Block, scan.NewEnemy) && cold.Ai is not null && (cold.InCombat ? AiSystem.Holds(next[i], cold) : looks))
            effects.Emit(i, scan.NewEnemy, SightEffect, Vector3.Distance(prev[i].Position, prev[scan.NewEnemy].Position));
    }

    /// <summary>
    /// Moves the looker's spot meters on by one turn: the sneakers it <paramref name="seen"/> fill, every other meter empties. The original drains
    /// every character's meters each frame (<c>FUN_1405cf130</c> → <c>FUN_140853aa0</c>), whatever it does, and the fade of a knocked-out or carried
    /// one clears their in-view flags (<c>FUN_140860ae0</c>, <b>Verified</b>), so they empty while it is out; a meter kept only while the looker
    /// watched for sneakers stayed full, and the stealth knock-out's chance on it was 0 for good (#2004).
    /// </summary>
    void AgeSpots(World world, int i, List<Sighting> seen, int every)
    {
        if (_slots[i].Spots is null && seen.Count == 0) return;

        _slots[i].Spots = AdvanceSpots(_slots[i].Spots, seen, every * world.TickSeconds, world.Characters);
    }

    /// <summary>
    /// A character (NPC or player) that keeps spot meters without picking fights: awake, not held (carried, caged, in bed or asleep), not treating.
    /// A fighter keeps them too: the sight test puts a sneaking enemy through the meter whatever the looker's own fight (<c>FUN_140857b10</c> →
    /// <c>FUN_140856cb0</c>, <b>Verified</b>), so a failed stealth knock-out's target that fights the attacker spots it when the stagger restarts
    /// the order, and the task ends (#1792).
    /// </summary>
    static bool Watches(CharacterCold c, byte task) =>
        c is { IsImprisoned: false, Medical.Incapacitated: false } && c.CarriedBy.IsNone
            && c.InSomething != Locks.HeldState.Bed
        && c.Ai is not { Behaviour: AiBehaviour.Sleep } && task != (byte)CharacterTask.Treat;

    /// <summary>
    /// Whether the character's senses only fade (<see cref="Fade"/>): the original's gate runs the fade instead of the AI update, whose start is
    /// the sense pass, for one carried, or down or dead while the get-up test fails (<c>FUN_1405d00b0</c>, <b>Verified</b>).
    /// </summary>
    static bool Fades(World world, int slot, CharacterCold cold, int every) =>
        !cold.CarriedBy.IsNone || cold.Medical!.Incapacitated && !AwakeLying(world, slot, cold, every);

    /// <summary>
    /// A downed character the original's sense gate lets look (<c>FUN_1405d00b0</c>: the AI update runs once the medical get-up test passes): one
    /// playing dead, or (engine choice, as <see cref="BodySystem.Schedule"/> decides on the waking tick from the last look) one whose knockout ends
    /// within two looks or is held down until it looks (<see cref="MedicalContext.GetUpUnasked"/>).
    /// </summary>
    static bool AwakeLying(World world, int slot, CharacterCold cold, int every)
    {
        var medical = cold.Medical!;
        if (medical.Dead || cold.Animal is not null) return false;

        return medical.PlayingDead || medical.WakesWithin((2 * every + world.StepTicks(slot)) * world.TickSeconds + cold.MedicalBudgetSeconds);
    }

    /// <summary>
    /// Fills <paramref name="scan"/> for a look (or a forced sense) of the looker in <paramref name="i"/> with outdoor sight
    /// <paramref name="outdoor"/>: what a finder reads (<see cref="FoeScan"/>) and the senses' own fields (<see cref="SenseFields"/>). The scan is
    /// filled in the caller's local, not returned: a copy of the large struct cost more than the look's setup.
    /// </summary>
    void LookScan(out Scan scan, World world, int i, CharacterCold cold, WarTargets war, float outdoor, EffectBuffer? effects)
    {
        FoeScan(out scan, world, i, cold, war, FoeFinder.Enemies, keepSenses: true);
        SenseFields(ref scan, world, i, cold, outdoor, effects);
    }

    /// <summary>
    /// Fills <paramref name="scan"/> with what a finder's read of the senses takes (<see cref="Pick"/>, <see cref="Candidate"/>,
    /// <see cref="Score"/>) for the looker in <paramref name="i"/>; the senses' own fields (<see cref="SenseFields"/>) stay at their defaults, as no
    /// finder reads them. <paramref name="keepSenses"/> false reads a block it does not keep.
    /// </summary>
    void FoeScan(out Scan scan, World world, int i, CharacterCold cold, WarTargets war, FoeFinder finder, bool keepSenses)
    {
        var at = world.Characters.Previous[i].Position;
        scan = default;

        scan.Table = world.Characters;
        scan.Relations = Relations;
        scan.World = world;
        scan.Memory = Memory;
        scan.Self = i;
        scan.Faction = cold.Faction;
        scan.Squad = cold.SquadId;
        scan.Eye = at;
        scan.Cold = cold;
        scan.Human = world.Players.WithHuman(world, cold);
        scan.Aggro = this;
        scan.Sight = world.Sight;
        scan.Best = -1;
        scan.BestD2 = float.MaxValue;
        scan.NewEnemy = -1;
        scan.BestScore = float.NegativeInfinity;
        scan.Combat = Combat;
        scan.Player = cold.IsPlayer;
        scan.Hold = Orders.Holding(cold) && cold.Fighter?.Crossbow is null;
        scan.HoldPost = Orders.Holding(cold) && !Orders.RangedExempt(cold);
        scan.Prone = cold.Medical?.Prone == true;
        scan.Animal = cold.Fighter?.IsAnimal == true;
        scan.HoldPoint = Orders.HoldPointOf(cold, at);
        scan.Tick = (ulong)world.Tick;
        scan.Finder = finder;
        scan.War = war;
        scan.Towns = Towns;
        scan.Employer = EmployerOf(world, cold, out scan.Hirer);
        scan.Home = finder == FoeFinder.Territory ? Territory(cold) : default;
        scan.Block = keepSenses ? _slots[i].Senses ??= new SenseBlock() : _slots[i].Senses ?? new SenseBlock();
    }

    /// <summary>
    /// The fields only the senses read (<see cref="Look"/>, <see cref="Fade"/> and the forced sense): sight and hearing, the gather's lists, the
    /// spot meters, the looker's fight and the squad's shared sightings.
    /// </summary>
    void SenseFields(ref Scan scan, World world, int i, CharacterCold cold, float outdoor, EffectBuffer? effects)
    {
        var id = new CharacterId(i, world.Characters.Previous[i].Generation);

        scan.Side = world.Players.OfCharacter(cold);
        scan.PlayerFaction = world.Players.IsPlayed(cold.Faction);
        scan.Range = world.Sight.MaxRange(i, outdoor);
        scan.Outdoor = outdoor;
        scan.Fights = Combat ?? world.SystemOf<CombatSystem>();
        scan.Seed = world.Seed;
        scan.Key = Rng.Key(id);
        scan.PlayerSlots = _census.PlayerSlotsOf(cold.Faction);
        scan.ClanKin = ClanKin(world);
        scan.SharedBudget = world.Settings.Server?.SharedPerLook ?? int.MaxValue;
        scan.Census = _census;
        scan.Spots = _slots[i].Spots;
        scan.Heard = _slots[i].Heard;
        scan.Sightings = effects is null ? null : s_sightings ??= [];
        scan.Effects = effects;
        scan.FightTarget = cold.InCombat && scan.Fights is { } combat ? combat.StateOf(id).TargetSlot : -1;
        scan.SharedSquad = SharedSquadOf(world, cold);
        scan.Shared = _shared;
        scan.SharedReach = 2 * world.Sight.SightRange(i, outdoor);
        scan.SharedAges = scan.SharedSquad is { } squad && _shared.Ages(world, squad);
    }

    /// <summary>
    /// The squad of <paramref name="cold"/> when it shares its sightings (<see cref="SharedSightings.Shares"/>), else null.
    /// </summary>
    static Squad? SharedSquadOf(World world, CharacterCold cold) =>
        cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { } squad && SharedSightings.Shares(world, squad) ? squad : null;

    /// <summary>
    /// The faction <paramref name="cold"/>'s squad is contracted to (<see cref="Scan.Employer"/>): the mission employer's (the hirer) for signal 12,
    /// the mission town's owner for 15 and 31; -1 otherwise. <paramref name="hirer"/>: the mission employer's slot (<see cref="Scan.Hirer"/>).
    /// </summary>
    static int EmployerOf(World world, CharacterCold cold, out int hirer)
    {
        hirer = -1;
        if (cold.Ai?.Squad.Ai is not { Contract.Signal: 12 or 15 or 31 } board) return -1;

        var table = world.Characters;
        if (board.MissionEmployer is { IsNone: false } id && id.Slot < table.HighWater && table.Previous[id.Slot].Generation == id.Generation
            && table.Cold(id.Slot) is not null)
        {
            hirer = id.Slot;
        }

        // Contract_DefendPlayerBase (15) and Campaign_DefendPlayerBase (31, the same hook and start): the exempt faction is the owner of its mission
        // town, the player town nearest the platoon leader when it started (FUN_14028a290 against the town FUN_14028a170 set), not a stored hirer;
        // none without a player town.
        if (board.Contract.Signal != 12) return world.Buildings.FindTown(board.ContractTown.PlayerTown)?.Owner ?? -1;

        return hirer >= 0 ? table.Cold(hirer)!.Faction : -1;
    }

    /// <summary>
    /// The territorial circle (<c>FUN_140926d50</c> from <c>FUN_14059fd70</c>, <b>Verified</b>): the squad's home town's point (a nest's: its centre,
    /// <see cref="Squad.HomeCentre"/>) and (1.3 x its radius)²; -1 for a nest marker or a zero-radius town, which contains nobody; 0 without a home
    /// town (no circle).
    /// </summary>
    (Vector2 Centre, float R2) Territory(CharacterCold cold)
    {
        if (cold.Ai?.Squad is not { } squad) return (default, 0);

        static float R2(TownData town) => TerritoryScale * town.Radius is var r && town.Type != TownType.NestMarker && r > 0 ? r * r : -1;

        if (squad.Ai is { Town: >= 0 } board && Towns is { } towns && board.Town < towns.Sites.Count)
        {
            var site = towns.Sites[board.Town];
            return (new Vector2(site.Position.X, site.Position.Z), R2(site.Town));
        }

        return Population?.NestOf(squad.Id) is { } nest ? (squad.HomeCentre, R2(nest)) : (default, 0);
    }

    /// <summary>
    /// The sense pass (<c>SensoryData</c> update <c>FUN_14085a070</c>, <b>Verified</b>; docs/game/perception.md "Senses"): the counts and the threats
    /// start again; every entry is sensed again (<see cref="SenseOne"/>) and refreshed (<see cref="Refresh"/>) or decayed (<see cref="Decay"/>), and
    /// counted (<see cref="Count"/>); then the characters gathered within the look's reach that have no entry are sensed and kept when sensed
    /// (<see cref="Visit"/>). The threat total it starts from is kept (<see cref="SenseBlock.LastThreat"/>): after fades, the one they left.
    /// </summary>
    static void Look(ref Scan s)
    {
        var b = s.Block;
        b.LastThreat = b.ThreatToMe + b.ThreatToAllies;
        ClearCounts(b);
        if (b.PushedTick + 1 < s.World.Tick) b.Pushed.Clear();
        b.NearestEnemy = float.MaxValue;
        b.Faded = false;
        var table = s.Table;
        var prev = table.Previous;
        var list = b.EntryList;
        int w = 0;

        for (int k = 0; k < list.Count; k++)
        {
            var e = list[k];
            int t = e.Target;
            if ((uint)t >= (uint)table.HighWater || !prev[t].Alive || prev[t].Generation != e.Generation || table.Cold(t) is not { } c)
                continue;

            bool keep = true;
            if (SenseOne(ref s, t, c, out bool seen, out bool heard)) Refresh(ref s, ref e, t, c, seen, heard);
            else keep = Decay(ref s, ref e, t, c);

            Count(ref s, e, c);
            if (keep) list[w++] = e;
        }

        list.RemoveRange(w, list.Count - w);
        if (b.Witnessed.Count > 0) Rewitness(b, s.World, s.Faction);
        if (b.Provoked.Count > 0) Reprovoke(b, s.World);
        VisitKin(ref s);
        VisitFighters(ref s);
        VisitShared(ref s);
        s.Gathered = 0;
        s.FarPass = false;

        // The range is on the ground plane (X/Z), as the original's gather over the grid (FUN_1409ff210, Verified). QueryWithinWhile tests
        // the last tick's positions against the outer radius of each pass. The range is never negative (LookScan's outdoor sight is at
        // least 0), so the larger of its square and NoiseFar's is the far query's radius squared.
        s.World.Grid.QueryWithinWhile(s.Eye.X, s.Eye.Z, GatherNear, ref s, Visit);
        if (!s.Far || s.Gathered >= GatherCap) return;

        s.FarPass = true;
        s.World.Grid.QueryWithinWhile(s.Eye.X, s.Eye.Z, MathF.Max(s.Range, NoiseFar), ref s, Visit);
    }

    /// <summary>
    /// The counts, the threats list and the sums start again (a pass's start; a fade's only when it finds no entry). The nearest enemy's distance
    /// is the pass's alone to reset.
    /// </summary>
    static void ClearCounts(SenseBlock b)
    {
        b.ThreatList.Clear();
        b.Enemies = b.CagedEnemies = b.Neutrals = b.Allies = b.AlliesDown = 0;
        b.ThreatToMe = b.ThreatToAllies = b.Aggression = 0;
    }

    /// <summary>
    /// The look of a carried or unconscious character (<c>SensoryData::fade</c> <c>FUN_140859220</c>, <b>Verified</b>): every entry decays
    /// (<see cref="Decay"/>) as one not sensed; nobody new is gathered and nothing is sensed again. The counts, the threats list and the sums are
    /// cleared only by a fade that finds no entry when it begins, so until every entry has decayed away the block holds what the last pass
    /// counted, and the pass after the fades takes its last threat total from it.
    /// </summary>
    static void Fade(ref Scan s)
    {
        var b = s.Block;

        // The clears sit behind the entry map's count (cmp [rsi+0x28], 0, tested before the decay); +0x0 (the nearest enemy) and +0x9c (the last
        // threat total) are not written at all.
        if (b.EntryList.Count == 0) ClearCounts(b);

        b.Faded = true;
        var table = s.Table;
        var prev = table.Previous;
        var list = b.EntryList;
        int w = 0;

        for (int k = 0; k < list.Count; k++)
        {
            var e = list[k];
            int t = e.Target;
            if ((uint)t >= (uint)table.HighWater || !prev[t].Alive || prev[t].Generation != e.Generation || table.Cold(t) is not { } c)
                continue;

            if (Decay(ref s, ref e, t, c)) list[w++] = e;
        }

        list.RemoveRange(w, list.Count - w);
    }

    /// <summary>
    /// The forced sense (<c>FUN_140858f40</c>, docs/game/perception.md "Senses"): <paramref name="looker"/> is told of <paramref name="target"/>
    /// (<c>AI::underMeleeAttack</c>, a massive alarm): a new entry is made as seen (tags, threats and counts as at a look), an existing one is marked
    /// seen (<see cref="ForceKnown"/>). A new entry's perception update runs the witness function (<see cref="Crime.CrimeSystem.Sensed"/>). Serial
    /// phases only.
    /// </summary>
    public void Force(World world, int looker, int target)
    {
        var table = world.Characters;
        var prev = table.Previous;

        if (looker == target || (uint)looker >= (uint)_slots.Length || (uint)target >= (uint)table.HighWater || _slots[looker].Generation < 0
            || !prev[looker].Alive || !prev[target].Alive || table.Cold(looker) is not { Medical: not null } cold
            || table.Cold(target) is not { } tc)
        {
            return;
        }

        var b = _slots[looker].Senses ??= new SenseBlock();
        int gen = prev[target].Generation, k = b.IndexOf(target, gen);
        if (SharedSquadOf(world, cold) is { } squad) _shared.Saw(squad, new CharacterId(target, gen));

        if (k >= 0)
        {
            ForceKnown(world, looker, cold, b, k, tc);
            return;
        }

        var war = cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { War.IsSet: true } assaulting ? assaulting.War : WarTargets.None;
        LookScan(out var scan, world, looker, cold, war, MathF.Max(0, RangeOf(cold, Settings.SightRange)), null);
        scan.FullTags = true;
        var entry = new SenseEntry { Target = target, Generation = gen };
        Refresh(ref scan, ref entry, target, tc, true, false);
        Count(ref scan, entry, tc);

        // A full block may refuse it (SenseBlock.Cap, an engine choice): then there is no new entry to update. The witness function's
        // reaction forces this sense again (React → AttackTarget → Witness → Threaten), which without the entry recursed until the stack overflowed.
        if (!Insert(scan, b.LowerBound(target), entry)) return;

        // The new entry's perception update runs the witness function (FUN_140858f40 → FUN_1408580d0 → FUN_140854d10).
        world.SystemOf<Crime.CrimeSystem>()?.Sensed(world, looker, target);
    }

    /// <summary>
    /// The forced sense of a character that <paramref name="looker"/> already has an entry of (<paramref name="k"/>): the entry is marked seen. Its
    /// threat is also taken at once when its fight targets the looker (<b>engine</b>: the original's AI update runs its sense pass right before
    /// the chooser, <c>FUN_1405112b0</c>, so the replan an attack asks for reads a current threats list; Meitou's look runs once in
    /// <see cref="AggroSettings.ScanEveryTicks"/>), but not for a looker whose senses only fade (<see cref="Fades"/>): it runs no pass, and its
    /// block keeps what its last one counted.
    /// </summary>
    void ForceKnown(World world, int looker, CharacterCold cold, SenseBlock b, int k, CharacterCold tc)
    {
        var e = b.EntryList[k];
        e.Seen = true;
        b.EntryList[k] = e;

        var id = new CharacterId(e.Target, e.Generation);
        if (b.ThreatList.Contains(id) || tc.Faction == cold.Faction || !tc.InCombat || tc.Medical is not { Incapacitated: false }) return;
        if (Fades(world, looker, cold, world.Every(Settings.ScanEveryTicks))) return;

        var me = (looker, world.Characters.Previous[looker].Generation);
        if ((Combat ?? world.SystemOf<CombatSystem>())?.TargetOf(e.Target, e.Generation) != me) return;

        // This stands for the pass the original's replan runs first, which is where the threat rises from none: its alert voice.
        if (b.ThreatToMe + b.ThreatToAllies == 0) Alert(world, looker);

        b.ThreatList.Add(id);
        b.ThreatToMe += 1;
    }

    /// <summary>
    /// Tags an existing sense entry of <paramref name="looker"/> for its new fight target <paramref name="target"/> as <see cref="SenseTag.Enemy"/>
    /// (unless it is in a cage or the looker's own chained slave, matching <see cref="TagOf"/>). At high game speeds <see cref="World.Every"/>
    /// stretches the look cadence past <see cref="CombatSystem.PickSeconds"/> (75 ticks at 5x vs 30), so without this a fighter starting on a
    /// non-hostile target that does not fight back (a crawling slave, an arrest) had its first periodic pick see <see cref="SenseTag.Neutral"/> and
    /// drop the target (#1957). Serial phases only.
    /// </summary>
    internal void MarkFighting(World world, int looker, int target)
    {
        var table = world.Characters;
        if ((uint)looker >= (uint)_slots.Length || _slots[looker].Senses is not { } b) return;
        if ((uint)target >= (uint)table.HighWater || !table.Next[target].Alive) return;
        if (table.Cold(looker) is not { } cold || table.Cold(target) is not { } tc) return;
        if (HeldFast(cold.Faction, tc)) return;

        int k = b.IndexOf(target, table.Next[target].Generation);
        if (k < 0) return;

        var e = b.EntryList[k];
        if ((e.Tags & (SenseTag.Enemy | SenseTag.Ko)) != 0) return;

        bool wasNeutral = (e.Tags & SenseTag.Neutral) != 0;
        e.Tags = (e.Tags & ~(SenseTag.Ally | SenseTag.Neutral)) | SenseTag.Enemy;
        b.EntryList[k] = e;

        if (CharacterFacts.Down(tc) || tc.Medical is { Dead: true }) return;

        b.Enemies++;
        if (wasNeutral && b.Neutrals > 0) b.Neutrals--;

        float d2 = Vector3.DistanceSquared(table.Next[target].Position, table.Next[looker].Position);
        if (d2 < b.NearestEnemy) b.NearestEnemy = d2;
    }

    /// <summary>
    /// Refreshes <paramref name="looker"/>'s sense entry for <paramref name="target"/> once <paramref name="target"/> is no longer down (standing in
    /// for the original's AI update running its sense pass right before <c>checkOrders</c>, <c>FUN_1405112b0</c>): clears a stale
    /// <see cref="SenseTag.Ko"/> tag left over from when the target was unconscious and updates the counts so order 35 Running away does not see
    /// <see cref="SenseBlock.Enemies"/> at 0 and pop immediately on a rising meal. Serial phases only.
    /// </summary>
    internal void SenseStanding(World world, int looker, int target)
    {
        var table = world.Characters;
        var prev = table.Previous;
        if (looker == target || (uint)looker >= (uint)_slots.Length || (uint)target >= (uint)table.HighWater || _slots[looker].Generation < 0
            || !prev[looker].Alive || !prev[target].Alive || table.Cold(looker) is not { Medical: not null } cold
            || table.Cold(target) is not { } tc || CharacterFacts.Down(tc) || tc.Medical is { Dead: true })
            return;

        if (Fades(world, looker, cold, world.Every(Settings.ScanEveryTicks))) return;

        var b = _slots[looker].Senses;
        int gen = prev[target].Generation;
        int k = b is null ? -1 : b.IndexOf(target, gen);
        if (k < 0)
        {
            Force(world, looker, target);
            return;
        }

        var e = b!.EntryList[k];
        if ((e.Tags & SenseTag.Ko) == 0) return;

        var war = cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { War.IsSet: true } assaulting ? assaulting.War : WarTargets.None;
        LookScan(out var scan, world, looker, cold, war, MathF.Max(0, RangeOf(cold, Settings.SightRange)), null);
        scan.FullTags = true;

        bool wasAlly = (e.Tags & SenseTag.Ally) != 0;
        var at = prev[target].Position;
        e.Seen = true;
        e.Tick = world.Tick;
        e.Place = at;
        e.Tags = TagOf(ref scan, ref e, target, tc, at);
        b.EntryList[k] = e;
        Count(ref scan, e, tc);

        if (wasAlly && b.AlliesDown > 0) b.AlliesDown--;
        if ((e.Tags & SenseTag.Ally) != 0)
        {
            if (tc.Medical is { Incapacitated: false, Prone: false, Dead: false }) b.Allies++;
            else b.AlliesDown++;
        }
    }

    /// <summary>
    /// <c>FUN_1405cb0a0</c>'s threat (<b>Verified</b>: it appends the target to the AI's <c>+0x78</c> list, SensoryData <c>+0x50</c>, the threats
    /// list, and forces the sense): <paramref name="target"/> is sensed by <paramref name="looker"/> (<see cref="Force"/>) and pushed
    /// (<see cref="SenseBlock.Pushed"/>): the original's next logic tick takes its immediate-threat flag from the list (<c>FUN_1404378f0</c>) and
    /// its AI update's sense pass then clears it before the chooser, so the push raises that flag at the looker's next think and no chooser finds
    /// the target on the list. Adds nothing to <see cref="SenseBlock.ThreatToMe"/> (the push adds no aggression). Serial phases only.
    /// </summary>
    internal void Threaten(World world, int looker, int target)
    {
        Force(world, looker, target);
        if ((uint)looker >= (uint)_slots.Length || _slots[looker].Senses is not { } b) return;

        if (b.PushedTick + 1 < world.Tick) b.Pushed.Clear();
        b.PushedTick = world.Tick;

        var id = world.Characters.IdOf(target);
        if (!b.Pushed.Contains(id)) b.Pushed.Add(id);
    }

    /// <summary>
    /// The crime victim <paramref name="looker"/> witnesses <paramref name="target"/>'s crime (<c>FUN_140854d10</c>'s <c>FUN_1405cb0a0</c> call,
    /// <b>Verified</b>): pushed as <see cref="Threaten"/> does, and since the original's push comes from the victim's own perception update after its
    /// sense pass cleared the list, every look until <paramref name="until"/> that senses the target puts it back on the threats list its chooser
    /// reads (<see cref="SenseBlock.Witnessed"/>); a look that does not sense it leaves it off. Adds nothing to <see cref="SenseBlock.ThreatToMe"/>.
    /// Serial phases only.
    /// </summary>
    internal void Witness(World world, int looker, int target, long until)
    {
        Threaten(world, looker, target);
        if ((uint)looker >= (uint)_slots.Length || _slots[looker].Senses is not { } b) return;

        var id = world.Characters.IdOf(target);
        int k = b.Witnessed.FindIndex(w => w.Id == id);

        if (k >= 0) b.Witnessed[k] = (id, until);
        else
            b.Witnessed.Add((id, until));
    }

    /// <summary>
    /// The witnessed culprits still held (<see cref="SenseBlock.Witnessed"/>) that this look senses and whose crime is still pending go back on the
    /// threats list after the look refilled it; a lapsed or dead one, or one whose crime ended, is dropped. A kidnapper still carrying off a body of
    /// the looker's <paramref name="faction"/> is kept as one whose crime is pending (Meitou fix, <see cref="Kidnap.KidnapRescue.CarriesOff"/>).
    /// </summary>
    static void Rewitness(SenseBlock b, World world, int faction)
    {
        var prev = world.Characters.Previous;
        int kept = 0;
        for (int k = 0; k < b.Witnessed.Count; k++)
        {
            var (id, until) = b.Witnessed[k];
            bool stands = until >= world.Tick && (uint)id.Slot < (uint)prev.Length && prev[id.Slot].Alive && prev[id.Slot].Generation == id.Generation;
            if (!stands || world.Characters.Cold(id.Slot) is not { } culprit) continue;
            if (culprit.Pending is null && !Kidnap.KidnapRescue.CarriesOff(world, culprit, faction)) continue;

            // The witness function runs only for an entry this pass senses (FUN_1408593d0 calls FUN_1408580d0 when seen or heard).
            if (!b.TryGet(id, out var entry) || !entry.Now) continue;

            b.Witnessed[kept++] = (id, until);
            if (!b.ThreatList.Contains(id)) b.ThreatList.Add(id);
        }

        b.Witnessed.RemoveRange(kept, b.Witnessed.Count - kept);
    }

    /// <summary>
    /// Records a direct provocation on <paramref name="looker"/> by <paramref name="target"/> until <paramref name="until"/> (Meitou fix,
    /// <see cref="World.StealthKoRetaliationFix"/>): pushes as <see cref="Threaten"/> does, puts <paramref name="target"/> onto
    /// <see cref="SenseBlock.ThreatList"/> at once and keeps it there across sense passes until <paramref name="until"/> while still sensed
    /// (<see cref="SenseBlock.Provoked"/>). Serial phases only.
    /// </summary>
    internal void Provoke(World world, int looker, int target, long until)
    {
        Threaten(world, looker, target);
        if ((uint)looker >= (uint)_slots.Length || _slots[looker].Senses is not { } b) return;

        var id = world.Characters.IdOf(target);
        int k = b.Provoked.FindIndex(p => p.Id == id);
        if (k >= 0) b.Provoked[k] = (id, Math.Max(b.Provoked[k].Until, until));
        else b.Provoked.Add((id, until));

        if (!b.ThreatList.Contains(id)) b.ThreatList.Add(id);
    }

    /// <summary>
    /// Keeps active provocation entries (<see cref="SenseBlock.Provoked"/>) that are still alive, up and sensed on <see cref="SenseBlock.ThreatList"/>
    /// after a sense pass refilled it.
    /// </summary>
    static void Reprovoke(SenseBlock b, World world)
    {
        var prev = world.Characters.Previous;
        int kept = 0;
        for (int k = 0; k < b.Provoked.Count; k++)
        {
            var (id, until) = b.Provoked[k];
            bool stands = until >= world.Tick && (uint)id.Slot < (uint)prev.Length && prev[id.Slot].Alive && prev[id.Slot].Generation == id.Generation;
            if (!stands || world.Characters.Cold(id.Slot) is not { } culprit || CharacterFacts.Down(culprit)) continue;
            if (!b.TryGet(id, out var entry) || !entry.Now) continue;

            b.Provoked[kept++] = (id, until);
            if (!b.ThreatList.Contains(id)) b.ThreatList.Add(id);
        }

        b.Provoked.RemoveRange(kept, b.Provoked.Count - kept);
    }

    /// <summary>
    /// The forced sense (<c>FUN_140858f40</c>, docs/game/perception.md "Spotting a sneaker"): <paramref name="looker"/> has been told of
    /// <paramref name="target"/> (a massive alarm, a blow or bolt that landed on it, a dialogue attack) and goes on its watcher list as seen, whether
    /// or not it sees it. Only a player-side target keeps the list (the arrows and the sneak XP read it). Serial phases only.
    /// </summary>
    public void Notice(World world, CharacterId looker, CharacterId target)
    {
        var table = world.Characters;

        if (!table.TryResolveNext(target, out int t) || !table.TryResolveNext(looker, out int l) || table.Cold(t) is not { } sneaker
            || table.Cold(l) is not { } watcher)
        {
            return;
        }

        Force(world, l, t);
        if (watcher.Faction == sneaker.Faction || !world.Players.WithHuman(world, sneaker))
            return;

        Watch(world, sneaker, looker, StealthExposure.Detected);
    }

    /// <summary>
    /// The gather (<c>FUN_14085a8d0</c>): a character within the look's reach that has no entry yet (those with one were sensed or decayed before) is
    /// sensed, and kept as a new entry when seen or heard; the near pass and the far pass of <see cref="Look"/> take up to the engine cap
    /// (<see cref="GatherCap"/>; the original has none), returning false once the cap is reached so the grid stops scanning remaining cells.
    /// </summary>
    static bool Visit(int slot, ref Scan s)
    {
        int cap = s.FarPass ? GatherCap : GatherCap + GatherExtra;
        if (s.Gathered >= cap) return false;
        if (slot == s.Self) return true;

        // Only the far pass has an inner radius. Skip the neighbours the near pass already covered.
        if (s.FarPass)
        {
            var p = s.Table.Previous[slot].Position;
            float d2 = Vector2.DistanceSquared(new Vector2(p.X, p.Z), new Vector2(s.Eye.X, s.Eye.Z));
            if (d2 <= GatherNear * GatherNear) return true;
        }

        var list = s.Block.EntryList;
        int at = s.Block.LowerBound(slot);
        if (at < list.Count && list[at].Target == slot) return true;

        s.Gathered++;
        if (s.Table.Cold(slot) is not { } c || !SenseOne(ref s, slot, c, out bool seen, out bool heard)) return s.Gathered < cap;

        var e = new SenseEntry { Target = slot, Generation = s.Table.Previous[slot].Generation };
        Refresh(ref s, ref e, slot, c, seen, heard);
        Count(ref s, e, c);
        if (Insert(s, at, e)) NoteEnemy(ref s, e);
        return s.Gathered < cap;
    }

    /// <summary>
    /// A squad or a fight of more than <see cref="CrowdFrom"/> is a crowd: a look visits only its nearest <see cref="CrowdVisits"/> outside the
    /// gather's quota (engine choice), since the block keeps <see cref="SenseBlock.Cap"/> entries whatever is sensed. One up to that size is visited
    /// whole. A battle of thousands otherwise sensed every one of them at every look.
    /// </summary>
    internal const int CrowdFrom = 256;

    /// <summary>
    /// How many of a crowd a look visits.
    /// </summary>
    const int CrowdVisits = 64;

    /// <summary>
    /// The worker thread's selection of the nearest in a crowd (made on its first use).
    /// </summary>
    [ThreadStatic] static NearestSlots? s_crowd;

    /// <summary>
    /// The worker thread's set of those whose fight targets the looker (<see cref="NearestFighters"/>, made on its first use).
    /// </summary>
    [ThreadStatic] static HashSet<int>? s_against;

    /// <summary>
    /// The kin of a look: the looker's squad mates, and every other character of the player for one of the player's, are sensed at each look outside
    /// the gather's quota and may take the place of a bystander's or a farther ally's entry in a full block (<see cref="Room"/>). The original's
    /// sensed map has no bound and no quota (<b>Verified</b>), and its protect goals (143, 15) read their mates in it; Meitou's engine caps would
    /// otherwise leave a mate unsensed among the first strangers the grid hands the gather in a town, and nobody would come to its fight.
    /// </summary>
    static void VisitKin(ref Scan s)
    {
        if (s.Squad >= 0 && s.World.Squads.Find(s.Squad) is { } squad)
        {
            if (squad.Members.Count > CrowdFrom) VisitSquadCrowd(ref s, squad);
            else foreach (var m in squad.Members) VisitKin(ref s, m.Slot, m.Generation, out _);
        }

        if (!s.Player || s.PlayerSlots is not { } players) return;

        if (s.ClanKin) VisitClanKin(ref s, players);
        else foreach (int slot in players) VisitKin(ref s, slot, s.Table.Previous[slot].Generation, out _);
    }

    /// <summary>
    /// The kin of a squad too large to visit whole: its <see cref="CrowdVisits"/> members nearest the looker.
    /// </summary>
    static void VisitSquadCrowd(ref Scan s, Squad squad)
    {
        var prev = s.Table.Previous;
        var x = s.Table.PreviousX;
        var y = s.Table.PreviousY;
        var z = s.Table.PreviousZ;
        var crowd = s_crowd ??= new NearestSlots();
        crowd.Begin(CrowdVisits);

        // From about the looker's own place in the list on, and round: neighbours in it tend to stand together, so the search closes in at once.
        // The answer does not depend on the order.
        var members = squad.Members;
        int first = Math.Clamp(s.Self - members[0].Slot, 0, members.Count - 1);
        for (int k = 0; k < members.Count; k++)
        {
            int at = first + k, slot = members[at < members.Count ? at : at - members.Count].Slot;
            if ((uint)slot < (uint)x.Length) crowd.Add(slot, Vector3.DistanceSquared(new Vector3(x[slot], y[slot], z[slot]), s.Eye));
        }

        foreach (int slot in crowd.Nearest()) VisitKin(ref s, slot, prev[slot].Generation, out _);
    }

    /// <summary>
    /// The clan of a look (<see cref="ServerScaling.ClanKinLooks"/>), in slot order: those beyond the reach of the looker's senses (its sight, the
    /// shared sightings' twice that, and the players' hearing, <see cref="PlayerHearRange"/>) are not sensed whatever is done with them, so they are
    /// passed by; so are the squad mates, which were visited with the squad.
    /// </summary>
    static void VisitClanKin(ref Scan s, List<int> clan)
    {
        var prev = s.Table.Previous;
        float reach = MathF.Max(MathF.Max(s.Range, s.SharedReach), PlayerHearRange);
        float reach2 = reach * reach;

        foreach (int slot in clan)
        {
            if (Vector3.DistanceSquared(prev[slot].Position, s.Eye) > reach2) continue;
            if (s.Squad >= 0 && s.Table.Cold(slot) is { } c && c.SquadId == s.Squad) continue;

            VisitKin(ref s, slot, prev[slot].Generation, out _);
        }
    }

    /// <summary>
    /// Senses a kin or fighter, or with <paramref name="kin"/> false a shared sighting (an ordinary entry); true when the full block had no room
    /// for it (<see cref="Insert"/>), <paramref name="enemy"/> when it is tagged an enemy.
    /// </summary>
    static bool VisitKin(ref Scan s, int slot, int generation, out bool enemy, bool kin = true)
    {
        enemy = false;
        var prev = s.Table.Previous;
        if (slot == s.Self || (uint)slot >= (uint)prev.Length || !prev[slot].Alive || prev[slot].Generation != generation)
            return false;

        var list = s.Block.EntryList;
        int at = s.Block.LowerBound(slot);
        if (at < list.Count && list[at].Target == slot) return false;
        if (!kin && s.SharedBudget-- <= 0) return false;
        if (s.Table.Cold(slot) is not { } c || !SenseOne(ref s, slot, c, out bool seen, out bool heard)) return false;

        var e = new SenseEntry { Target = slot, Generation = generation };
        Refresh(ref s, ref e, slot, c, seen, heard);
        Count(ref s, e, c);
        bool kept = Insert(s, at, e, kin);
        enemy = IsEnemy(e);
        if (kept) NoteEnemy(ref s, e);

        return !kept;
    }

    /// <summary>
    /// The worker thread's list of a squad's shared sightings a look gathers (made on its first use).
    /// </summary>
    [ThreadStatic] static List<CharacterId>? s_shared;

    /// <summary>
    /// The shared sightings of a look: every character in the looker's squad's seen set is gathered (<c>FUN_140860900</c> adds them to the pass's
    /// list, <b>Verified</b>) and sensed outside the quota as an ordinary entry; one with an entry was sensed again with the entries.
    /// </summary>
    static void VisitShared(ref Scan s)
    {
        if (s.SharedSquad is not { } squad) return;

        var list = s_shared ??= [];
        s.Shared.Gather(squad, s.SharedAges, list);

        // With a budget short of the list (a server's look, <see cref="ServerScaling.SharedPerLook"/>) the list is taken from a start that moves with
        // the tick and the looker, so the same few characters do not use it up at every look and the rest are never sensed.
        int count = list.Count;
        int first = s.SharedBudget < count ? (int)((s.Tick + (ulong)s.Self) % (ulong)count) : 0;

        for (int k = 0; k < count; k++)
        {
            var id = list[(first + k) % count];
            VisitKin(ref s, id.Slot, id.Generation, out _, kin: false);
        }
    }

    /// <summary>
    /// The fights of a look: every character in a fight within the look's reach (the sight range, or the noise reach) is sensed at each look outside
    /// the gather's quota and may take the place of a bystander's entry in a full block, an enemy also that of an ally past the allies' share
    /// (<see cref="Room"/>). The original's sensed map has no bound (<b>Verified</b>), and the goals that join other people's fights (34, 15, 288, 143's
    /// attacker test, the attack on sight of a fighter) read the fighter and its victim in it; with Meitou's caps both could be missed among the
    /// first strangers of a crowd. The looker's own squad mates were visited as kin already.
    /// </summary>
    static void VisitFighters(ref Scan s)
    {
        if (s.Census?.FighterSlots is not { Count: > 0 } fighters) return;

        var prev = s.Table.Previous;
        float reach = MathF.Max(s.Range, NoiseFar), r2 = reach * reach;

        // The squared distance from which a full block refuses an enemy that does not fight the looker, and one of the looker's faction.
        float enemies = float.MaxValue, own = float.MaxValue;

        var visited = fighters.Count > CrowdFrom ? NearestFighters(ref s, fighters, r2) : CollectionsMarshal.AsSpan(fighters);
        foreach (int slot in visited)
        {
            float d2 = Vector3.DistanceSquared(prev[slot].Position, s.Eye);
            if (d2 > r2 || s.Table.Cold(slot) is not { } c || s.Squad >= 0 && c.SquadId == s.Squad) continue;

            bool mine = c.Faction == s.Faction;
            if (d2 >= (mine ? own : enemies) && !Opposes(s, slot, prev[slot].Generation)) continue;
            if (!VisitKin(ref s, slot, prev[slot].Generation, out bool enemy)) continue;

            // Refused: a farther one of the same side finds no room either (Room), so the rest of a battle is passed by on its distance.
            if (enemy) enemies = MathF.Min(enemies, d2);
            else if (mine) own = MathF.Min(own, d2);
        }
    }

    /// <summary>
    /// The fighters a look visits when there are more than <see cref="CrowdFrom"/>: the nearest of those within the reach
    /// (<paramref name="reach2"/>, squared) that are no squad mates of the looker, and wherever they stand the looker's own target and whoever
    /// fights the looker, so no threat to it is missed.
    /// </summary>
    static ReadOnlySpan<int> NearestFighters(ref Scan s, List<int> fighters, float reach2)
    {
        var x = s.Table.PreviousX;
        var y = s.Table.PreviousY;
        var z = s.Table.PreviousZ;
        var squads = s.Table.SquadColumn;
        var against = s_against ??= [];
        against.Clear();
        s.Fights?.AttackersOn(s.Self, against);
        if (s.FightTarget >= 0) against.Add(s.FightTarget);
        var crowd = s_crowd ??= new NearestSlots();
        crowd.Begin(CrowdVisits);

        // Those first, the target before all (a distance below 0): the search then passes most of the others by on their distance alone.
        var fighting = s.Table.ColumnOf(ColdColumn.InCombat);
        foreach (int slot in against)
        {
            if ((uint)slot >= (uint)x.Length || fighting[slot] == 0 || s.Squad >= 0 && squads[slot] == s.Squad) continue;

            if (Vector3.DistanceSquared(new Vector3(x[slot], y[slot], z[slot]), s.Eye) <= reach2) crowd.Add(slot, slot == s.FightTarget ? -2 : -1);
        }

        // From the looker's own opponent on, and round, as the squad's search does.
        int first = Math.Max(0, fighters.BinarySearch(s.FightTarget));
        AddFighters(ref s, crowd, against, reach2, first, fighters.Count);
        AddFighters(ref s, crowd, against, reach2, 0, first);

        return crowd.Nearest();
    }

    /// <summary>
    /// Rejects fighters in groups on horizontal distance alone. A hit still takes the full distance test and tie break in the original order.
    /// </summary>
    static void AddFighters(ref Scan s, NearestSlots crowd, HashSet<int> against, float reach2, int first, int end)
    {
        var census = s.Census!;
        var x = s.Table.PreviousX;
        var y = s.Table.PreviousY;
        var z = s.Table.PreviousZ;
        var squads = s.Table.SquadColumn;

        for (int at = first; at < end; at += ColumnBits.Word)
        {
            int count = Math.Min(ColumnBits.Word, end - at);
            ulong hits = census.FightersIn(at, count, s.Eye, MathF.Min(reach2, crowd.Limit));
            for (; hits != 0; hits &= hits - 1)
            {
                int slot = census.FighterSlots[at + BitOperations.TrailingZeroCount(hits)];
                if (s.Squad >= 0 && squads[slot] == s.Squad) continue;

                float d2 = Vector3.DistanceSquared(new Vector3(x[slot], y[slot], z[slot]), s.Eye);
                if (d2 > reach2 || crowd.Beyond(d2) || against.Contains(slot)) continue;

                crowd.Add(slot, d2);
            }
        }
    }

    /// <summary>
    /// Puts a new entry at <paramref name="at"/>; with the block full another entry makes room (<see cref="Room"/>), else the new one is not kept.
    /// </summary>
    static bool Insert(in Scan s, int at, in SenseEntry e, bool kin = false)
    {
        var list = s.Block.EntryList;

        if (list.Count >= SenseBlock.Cap)
        {
            int room = Room(s, e, kin);
            if (room < 0) return false;

            Replace(list, room, at, e);
            return true;
        }

        list.Insert(at, e);
        return true;
    }

    /// <summary>
    /// Notes an enemy the look sensed anew and kept as its <see cref="Scan.NewEnemy"/>: the first one the block still holds. One a full block does not
    /// keep would be new again at every look, and nothing that thinks could read it.
    /// </summary>
    static void NoteEnemy(ref Scan s, in SenseEntry e)
    {
        if (IsEnemy(e) && (s.NewEnemy < 0 || !Holds(s.Block, s.NewEnemy))) s.NewEnemy = e.Target;
    }

    /// <summary>
    /// Whether the block holds an entry of the character in <paramref name="slot"/>.
    /// </summary>
    static bool Holds(SenseBlock block, int slot)
    {
        int at = block.LowerBound(slot);
        return at < block.EntryList.Count && block.EntryList[at].Target == slot;
    }

    /// <summary>
    /// What <c>list.RemoveAt(room)</c> then <c>list.Insert(at, e)</c> (<paramref name="at"/> counted before the removal) leave, in one shift of only
    /// the entries between the two places: the full block takes a new entry in the place of another.
    /// </summary>
    static void Replace(List<SenseEntry> list, int room, int at, in SenseEntry e)
    {
        var span = CollectionsMarshal.AsSpan(list);

        if (room < at)
        {
            span.Slice(room + 1, at - room - 1).CopyTo(span.Slice(room, at - room - 1));
            span[at - 1] = e;
        }
        else
        {
            span.Slice(at, room - at).CopyTo(span.Slice(at + 1, room - at));
            span[at] = e;
        }
    }

    /// <summary>
    /// The entry a new one replaces in a full block (engine choice, docs/game/perception.md "Senses"): the one sensed longest ago (before this
    /// look); with every entry sensed at it, for a kin or enemy entry the farthest bystander (a neutral stranger, or a knocked-out character that is
    /// no ally); with only allies and standing enemies left, by the allies' share (<see cref="AllyShare"/>). Past it the farthest ally makes room for
    /// an enemy; up to it the allies stay, and the farthest enemy makes room for an ally, or for an enemy nearer than itself. A kin never takes the
    /// place of an ally nearer than itself. The looker's own opponents (<see cref="Opposes"/>) keep their places among the enemies, and a new one
    /// takes a farther place too. -1: none.
    /// A squad of more than <see cref="SenseBlock.Cap"/> would otherwise fill its mates' blocks with one another and never sense the enemy it
    /// fights; and in a battle the enemies would push out the nearest squad mates while far allies and downed enemies kept their places, so nobody
    /// came to a mate's fight (#2041), or in a crowd of them every squad mate (#3950).
    /// </summary>
    static int Room(in Scan s, in SenseEntry e, bool kin)
    {
        var list = s.Block.EntryList;
        int room = Oldest(list, (long)s.Tick);
        bool enemy = IsEnemy(e);
        if (room >= 0 || !kin && !enemy) return room;

        // The farthest bystander, ally and enemy that is no opponent, with their squared distances, and how many allies there are: one pass, as in a
        // battle each look asks this for dozens.
        int bystander = -1, ally = -1, foe = -1, allies = 0;
        float bystanderAt = -1, allyAt = -1, foeAt = -1;
        var entries = CollectionsMarshal.AsSpan(list);
        for (int k = 0; k < entries.Length; k++)
        {
            ref readonly var entry = ref entries[k];
            float d2 = Vector3.DistanceSquared(entry.Place, s.Eye);
            if ((entry.Tags & SenseTag.Ally) != 0)
            {
                allies++;
                if (d2 > allyAt) (ally, allyAt) = (k, d2);
            }
            else if (!IsEnemy(entry))
            {
                if (d2 > bystanderAt) (bystander, bystanderAt) = (k, d2);
            }
            else if (d2 > foeAt && !Opposes(s, entry.Target, entry.Generation)) (foe, foeAt) = (k, d2);
        }

        if (bystander >= 0) return bystander;

        float distance = Vector3.DistanceSquared(e.Place, s.Eye);
        if (enemy) return allies > AllyShare ? ally : foeAt > distance || Opposes(s, e.Target, e.Generation) ? foe : -1;

        bool mate = (e.Tags & SenseTag.Ally) != 0;
        if (mate && allies < AllyShare && foe >= 0) return foe;

        return (mate || allies > AllyShare) && allyAt > distance ? ally : -1;
    }

    /// <summary>
    /// The entries a full block keeps for allies while enemies would fill it (engine choice: half of it, so neither side crowds the other out).
    /// </summary>
    const int AllyShare = SenseBlock.Cap / 2;

    /// <summary>
    /// Whether a character fights the looker or is whom the looker fights, as of the last tick.
    /// </summary>
    static bool Opposes(in Scan s, int slot, int generation) =>
        slot == s.FightTarget || s.Fights?.TargetOf(slot, generation) is { } target && target.Slot == s.Self;

    /// <summary>
    /// Whether an entry is tagged ENEMY and not knocked out.
    /// </summary>
    static bool IsEnemy(in SenseEntry e) => (e.Tags & (SenseTag.Enemy | SenseTag.Ko)) == SenseTag.Enemy;

    /// <summary>
    /// The index of the entry sensed longest ago, before <paramref name="tick"/>; -1 when every entry was sensed at it.
    /// </summary>
    static int Oldest(List<SenseEntry> list, long tick)
    {
        var entries = CollectionsMarshal.AsSpan(list);
        int oldest = -1;
        long best = tick;
        for (int k = 0; k < entries.Length; k++)
        {
            if (entries[k].Tick < best) (oldest, best) = (k, entries[k].Tick);
        }

        return oldest;
    }

    #endregion

    #region Sensing one character

    /// <summary>
    /// Whether the looker senses <paramref name="slot"/> now (<c>FUN_1408593d0</c>: seen by <c>FUN_140857b10</c>, else heard by
    /// <c>FUN_140857500</c>). A sneaking target of another side fills the spot meters of a looker that keeps them (<see cref="Scan.Meters"/>,
    /// exposing the sneaker), and counts as seen in view only once its meter was full before this look, or when it is the looker's own fight target
    /// (engine choice: a chaser does not lose its quarry to the meter). Any other target is seen by the sight test, ending with the sight ray where
    /// <see cref="SightRay.Applies"/> asks for it. The squad's shared sightings come first, as in the original, but not for a sneaking character of a
    /// human clan off the looker's side, which goes through the meter (engine, multiplayer). The meter's watcher level is the look's verdict: seen
    /// is <see cref="StealthExposure.Detected"/>.
    /// </summary>
    static bool SenseOne(ref Scan s, int slot, CharacterCold c, out bool seen, out bool heard)
    {
        ref readonly var other = ref s.Table.Previous[slot];
        bool sneaking = (c.Orders & CharacterOrders.Sneak) != 0;
        float stealth = sneaking ? Orders.Stealth(c) : -1;
        bool metered = sneaking && c.Faction != s.Faction
            && !(s.Player && c.IsPlayer && s.Aggro.SameSide(s.Side, s.World.Players.OfCharacter(c)));
        heard = false;

        // Engine (multiplayer, #2775): a rival human clan's sneaker, or one a code mod marks contested, is spotted through the meter as an NPC
        // spots the player's, so the squad's shared sightings do not stand in for it; one the squad saw before it sneaked must be spotted again.
        var shared = metered && (c.IsPlayer || c.ContestedSneak) ? null : s.SharedSquad;

        // A character in the squad's shared sightings is seen within twice the range, and not at all beyond it: can-see's first test, before the
        // place test, the cone, the spot meter and the ray (FUN_140857b10, Verified).
        if (shared is not null && s.Shared.Holds(shared, new CharacterId(slot, other.Generation), s.SharedAges))
            seen = Vector3.Distance(s.Eye, other.Position) < s.SharedReach;
        else if (metered)
            seen = SpotsSneaker(ref s, slot, other.Generation, other.Position, stealth);
        else
        {
            seen = s.Sight.Sees(s.Self, slot, s.Eye, other.Position, s.Outdoor, stealth) > 0;

            // can-see ends with the sight ray for a pair with one side the player's, a sneaking target or one on screen (FUN_140857b10)
            if (seen && s.Cold is { } me && SightRay.Applies(s.World, me, slot, c, other.Position))
                seen = SightRay.Clear(s.World, s.Fights?.Buildings, s.Self, s.Eye, other.Position);
        }

        if (!seen && s.Effects is { } fx)
        {
            heard = Hears(s.World, s.Table, s.Self, slot, stealth, Rng.Hash(s.Seed, s.Key, RngPurpose.Sense, (s.Tick << 20) ^ (ulong)(uint)slot), fx,
                ref s.Heard, out bool xpCheck);

            // The check's stealth XP (FUN_1408c7330): its a is slot 125, the looker regarding the heard as an enemy (FUN_14079c950).
            if (xpCheck)
            {
                fx.Emit(s.Self, slot, HearingXpEffect,
                    (heard ? 1 : 0) | (Fighting(ref s, slot) || Regards(ref s, slot, c, other.Position, out _) ? 2 : 0));
            }
        }

        if (seen) s.SharedSeen?.Add(new CharacterId(slot, other.Generation));

        return seen || heard;
    }

    /// <summary>
    /// Whether the looker sees the sneaker in <paramref name="slot"/> (at <paramref name="at"/>) through its spot meter (<c>FUN_140856cb0</c>): in view
    /// and its meter full before this look, or its own fight target in view. Fills the meter of a looker that keeps them (<see cref="Scan.Meters"/>)
    /// and puts the looker on the sneaker's watcher list at the look's verdict (<see cref="ExposureEffect"/>): seen is
    /// <see cref="StealthExposure.Detected"/>, so the sneaker's arrows, its reveal to a rival clan (<see cref="Replication.StealthMasks"/>) and what
    /// the looker acts on agree.
    /// </summary>
    static bool SpotsSneaker(ref Scan s, int slot, int generation, Vector3 at, float stealth)
    {
        float v = s.Sight.Sees(s.Self, slot, s.Eye, at, s.Outdoor, stealth);
        if (v > 0 && !SightRay.Clear(s.World, s.Fights?.Buildings, s.Self, s.Eye, at)) v = 0;

        // A looker whose task has no alertness (in bed, asleep on the floor) fills no meter and sees no sneaker (FUN_140856cb0).
        float alertness = s.Cold is { } looker ? Orders.Alertness(looker) : Orders.SpotAlertness;
        if (alertness <= 0) v = 0;

        bool full = SpotOf(s.Spots, slot, generation) > 1;
        bool seen = v > 0 && (full || slot == s.FightTarget);

        if (s.Meters && v > 0 && !Sighted(s.Sightings!, slot))
            s.Sightings!.Add(new Sighting(slot, generation, Orders.SpotSeconds(v, s.Sight.SneakStealth(s.Self, slot, stealth), alertness)));

        // A looker that keeps no meters but sees it all the same (a meter still full from before) detects it too.
        if ((s.Meters || seen) && s.Effects is { } effects && Vector3.DistanceSquared(at, s.Eye) <= s.Range * s.Range)
        {
            var level = seen
                ? StealthExposure.Detected
                : v > 0 ? StealthExposure.Noticed : StealthExposure.Near;
            effects.Emit(s.Self, slot, ExposureEffect, (float)level);
        }

        return seen;
    }

    /// <summary>
    /// An entry sensed now (<c>FUN_1408580d0</c>): its place and time, seen and heard, its tags (<see cref="TagOf"/>); the threats
    /// (<c>addToThreatsAndFlockingList</c> <c>FUN_140854370</c>: a standing character of another faction whose fight targets the looker joins the
    /// threats list and adds 1 to <see cref="SenseBlock.ThreatToMe"/>, one fighting another of the looker's faction adds 1 to
    /// <see cref="SenseBlock.ThreatToAllies"/>; the original adds its aggression, Meitou has none; and its goal's aggression to
    /// <see cref="SenseBlock.Aggression"/>); an ally counts as standing or not; and the
    /// sensing hooks of the looker's squad package (war assault TEMP_ENEMY, hired ally TEMP_ALLY) tag it in the squad's memory.
    /// </summary>
    static void Refresh(ref Scan s, ref SenseEntry e, int slot, CharacterCold c, bool seen, bool heard)
    {
        var prev = s.Table.Previous;
        ref readonly var other = ref prev[slot];
        e.Seen = seen;
        e.Heard = heard;
        e.Tick = (long)s.Tick;
        e.Place = other.Position;
        e.Tags = TagOf(ref s, ref e, slot, c, other.Position);
        var b = s.Block;
        Threats(ref s, slot, c);

        if ((e.Tags & SenseTag.Ally) != 0)
        {
            if (c.Medical is { Incapacitated: false, Prone: false, Dead: false }) b.Allies++;
            else b.AlliesDown++;
        }

        if (s.Effects is { } fx && s.Squad >= 0 && s.Memory is not null && HookRuns(ref s, slot, c, other.Position))
            SenseHooks(ref s, fx, e, slot, c, other.Position);
    }

    /// <summary>
    /// The threats of a sensed entry (<c>addToThreatsAndFlockingList</c> <c>FUN_140854370</c>): a character of another faction not ragdolled or
    /// carried (<c>FUN_1407d1440</c>) adds the intended aggression of its goal (status <c>+0xac</c>) to <see cref="SenseBlock.Aggression"/>
    /// (<b>Verified</b>); a standing one whose fight targets the looker joins the threats list and adds 1 to <see cref="SenseBlock.ThreatToMe"/>; one
    /// fighting another of the looker's faction adds 1 to <see cref="SenseBlock.ThreatToAllies"/>.
    /// </summary>
    static void Threats(ref Scan s, int slot, CharacterCold c)
    {
        var prev = s.Table.Previous;
        ref readonly var other = ref prev[slot];
        var b = s.Block;
        if (c.Faction == s.Faction || Ragdolls.RagdollSystem.IsRagdoll(c)) return;

        b.Aggression += TaskAggression.OfGoal(c);
        if (!c.InCombat || c.Medical is not { Incapacitated: false } || s.Fights is not { } combat) return;

        var (ft, fg) = combat.TargetOf(slot, other.Generation);
        if (s.World.Players.Sparring.Opponent(slot) == ft) return;

        if (ft == s.Self && fg == prev[s.Self].Generation)
        {
            b.ThreatList.Add(new CharacterId(slot, other.Generation));
            b.ThreatToMe += 1;
        }
        else if (ft >= 0 && ft < s.Table.HighWater && prev[ft].Generation == fg && s.Table.Cold(ft) is { } fc && fc.Faction == s.Faction)
            b.ThreatToAllies += 1;
    }

    /// <summary>
    /// The sensing hooks of the looker's squad package on a sensed character (war assault TEMP_ENEMY and assault targets, hired ally TEMP_ALLY),
    /// emitted as effects. The sight pass's bandit fight tag is the dialogue system's (<see cref="Dialogue.DialogueSystem"/>, on the update turns).
    /// </summary>
    static void SenseHooks(ref Scan s, EffectBuffer fx, in SenseEntry e, int slot, CharacterCold c, Vector3 at)
    {
        // The sighting hooks of the assault packages (passing-by assault FUN_1402903c0, occupation FUN_140286c40, the war assault FUN_14028a3f0)
        // tag each sensed enemy with squad memory 4; the tag has no expiry and the package's end does not clear it. Their "in view" gate
        // (Character +0x1a9) is treated as always true: the simulation does not depend on the camera (engine choice).
        if (s.War.IsSet)
        {
            bool enemy = WarEnemy(ref s, c, at);
            if (enemy) fx.Emit(s.Self, slot, TagEffect, Dialogue.MemoryTag.TempEnemy);
            if (enemy || AssaultSensed(ref s, e, c, at)) fx.Emit(s.Self, slot, AssaultTargetEffect, 0);
        }

        if (s.Employer >= 0 && c.Faction == s.Employer)
            fx.Emit(s.Self, slot, TagEffect, Dialogue.MemoryTag.TempAlly);
    }

    /// <summary>
    /// The passing-by assault's update adds to its target set every character in its members' sensed lists with the enemy tag and not the KO one that
    /// is in a town, alive, awake and at posture 0 (<c>FUN_140294980</c>, <b>Verified</b>).
    /// </summary>
    static bool AssaultSensed(ref Scan s, in SenseEntry e, CharacterCold c, Vector3 at) =>
        (e.Tags & (SenseTag.Enemy | SenseTag.Ko)) == SenseTag.Enemy && c.Medical is { Dead: false, Incapacitated: false }
            && CharacterFacts.PostureZero(c)
        && s.Towns is { } towns && !AiSystem.HeldStatusTown(towns, s.World, c, at).IsNone;

    /// <summary>
    /// Whether the package sensing hooks run for a sensed character (<c>FUN_140859680</c>, <b>Verified</b>): when the listener or the target is in
    /// view (<c>+0x1a9</c>, <see cref="MedicalClock.InView"/>) or the target is of the player's side (<c>FUN_140856bc0</c>). A world that was
    /// never told a camera has nothing to test and runs them (engine choice).
    /// </summary>
    static bool HookRuns(ref Scan s, int target, CharacterCold tc, Vector3 targetAt)
    {
        if (s.World.View is null) return true;

        return s.World.Players.WithHuman(s.World, tc)
            || s.Cold is { } me && MedicalClock.InView(s.World, s.Self, me, s.Table.Previous[s.Self].Position)
            || MedicalClock.InView(s.World, target, tc, targetAt);
    }

    /// <summary>
    /// The tags of a sensed character (<c>FUN_1408580d0</c>, docs/game/perception.md "Sense tags"): KO when down or dead
    /// (<see cref="CharacterFacts.Down"/>), imprisoned, and ENEMY when the looker regards it an enemy (<see cref="Regards"/>; one with diplomatic
    /// status NEUTRAL instead; one in a cage and the looker's own slave NEUTRAL too, <see cref="EnemyUnlessHeld"/>), else ALLY when slot 126
    /// (<see cref="CharacterFacts.RegardsFriendly"/>) holds, else NEUTRAL; none of the three on the look its contract's hook spares it
    /// (<see cref="HirerSpares"/>).
    /// </summary>
    static SenseTag TagOf(ref Scan s, ref SenseEntry e, int slot, CharacterCold c, Vector3 at)
    {
        var tags = SenseTag.None;
        if (CharacterFacts.Down(c) || c.Medical is { Dead: true }) tags |= SenseTag.Ko;
        if (c.IsImprisoned) tags |= SenseTag.Imprisoned;
        if (Fighting(ref s, slot) && !EmployerSide(ref s, slot, c)) return tags | EnemyUnlessHeld(ref s, slot, c);

        // The rest (relations, disguise, squad memory, contracts, campaigns) is worked out again on the looker's full looks only (engine choice, for
        // the look's cost; FullTags). An enemy since caged, or enslaved and chained by the looker's faction, is worked out at once (#904, #3838).
        if (s.FullTags || e.Base == SenseTag.None || e.Base == SenseTag.Enemy && HeldFast(s.Faction, c))
        {
            e.Base = HirerSpares(ref s, slot, c, at) ? SenseTag.None
                : Regards(ref s, slot, c, at, out bool diplomat) ? diplomat ? SenseTag.Neutral : EnemyUnlessHeld(ref s, slot, c)
                : Friendly(ref s, slot, c)
                    ? SenseTag.Ally
                    : SenseTag.Neutral;
        }

        return tags | e.Base;
    }

    /// <summary>
    /// The enemy hook of the contract packages (vtable +0x58 of <c>Contract_HiredAlly</c>, <c>Contract_DefendPlayerBase</c> and
    /// <c>Campaign_DefendPlayerBase</c>, <c>FUN_140291230</c>, <b>Verified</b>; the perception update asks it before it tags an enemy ENEMY): one the
    /// looker regards as an enemy but its hirer as friendly (<see cref="HirerFriend"/>) is not tagged, and the squad's memory drops TEMP ENEMY,
    /// criminal and aggressor on it and takes TEMP ALLY. So the squad's own tags of a fight before the hire go once it senses its employer's people,
    /// who then no longer take the squad for an enemy over those tags either. The TEMP ENEMY their squad put on the hired squad's members in that
    /// fight is not touched. A culprit of the crime that turned the employer on the squad is spared, but keeps the tags
    /// (<see cref="Crime.CrimeSystem.HoldsBetrayal"/>).
    /// </summary>
    static bool HirerSpares(ref Scan s, int slot, CharacterCold c, Vector3 at)
    {
        if (s.Hirer < 0 || c.Faction == s.Faction || s.Cold is not { } me) return false;
        if (!CharacterFacts.RegardsEnemy(s.World, s.Memory, s.Relations, s.Self, me, slot, c, disguise: true) || !HirerFriend(ref s, slot, c))
            return false;

        if (CharacterFacts.DiplomaticStatus(c, at, s.Towns, !s.Human) || HeldFast(s.Faction, c)) return false;
        if (s.Squad < 0 || s.Memory is null || s.Effects is not { } fx) return true;

        // The original's perception update runs the witness function right after this hook (FUN_1408580d0, then FUN_140854d10), which puts the
        // culprit's tags back in the same call. Meitou's looks and witness sweeps run on different ticks, so the tags stay on it (engine choice):
        // cleared here, they could still be gone when the contract ends, and the next sweep would take the relation loss the contract leaves out.
        if (Crime.CrimeSystem.HoldsBetrayal(me, c)) return true;

        fx.Emit(s.Self, slot, UntagEffect, Dialogue.MemoryTag.TempEnemy);
        fx.Emit(s.Self, slot, UntagEffect, Dialogue.MemoryTag.Criminal);
        fx.Emit(s.Self, slot, UntagEffect, Dialogue.MemoryTag.Aggressor);
        fx.Emit(s.Self, slot, TagEffect, Dialogue.MemoryTag.TempAlly);
        return true;
    }

    /// <summary>
    /// Slot 126 as the perception update asks it (<c>FUN_1408580d0</c> calls <c>vfunc_126</c> with disguise true, <b>Verified</b>):
    /// <see cref="CharacterFacts.RegardsFriendly"/>.
    /// </summary>
    static bool Friendly(ref Scan s, int slot, CharacterCold c) =>
        s.Cold is { } me && CharacterFacts.RegardsFriendly(
            s.World, s.Memory, s.Relations,
            new CharacterId(s.Self, s.Table.Previous[s.Self].Generation), me,
            new CharacterId(slot, s.Table.Previous[slot].Generation), c, disguise: true);

    /// <summary>
    /// The tag of a character the looker regards as an enemy (<c>FUN_1408580d0</c>, <b>Verified</b>): ENEMY, but NEUTRAL for one in a cage or a
    /// chained slave its faction owns (<see cref="HeldFast"/>), whose TEMP_ENEMY tag the looker's squad then drops (<c>FUN_1406788d0</c>,
    /// <see cref="UntagEffect"/>). So slavers no longer take the captives they enslaved after a fight for enemies (#904), and a base's prisoner is no
    /// enemy near it for ever, which kept its turret guards from their meals (#3838). A slave out of its shackles stays an enemy: guards beat a slave
    /// whose escape their dialogue answers with an attack (#1660). The fight shortcut (<see cref="Fighting"/>) stands for that tag.
    /// </summary>
    static SenseTag EnemyUnlessHeld(ref Scan s, int slot, CharacterCold c)
    {
        if (!HeldFast(s.Faction, c)) return SenseTag.Enemy;

        if (s.Squad >= 0) s.Effects?.Emit(s.Self, slot, UntagEffect, Dialogue.MemoryTag.TempEnemy);
        return SenseTag.Neutral;
    }

    /// <summary>
    /// An imprisoned character (<c>+0x2f8</c> 2), or <c>FUN_14032e2a0</c> with the slave state test beside it: a slave (state 1) with the
    /// chained flag (<see cref="Locks.LockSystem.Chained"/>: shackles worn, picked open or not) whose owner is the looker's <paramref name="faction"/>
    /// (<b>Verified</b>, decompile).
    /// </summary>
    static bool HeldFast(int faction, CharacterCold c) =>
        c.IsImprisoned || c.SlaveState == 1 && c.SlaveOwner == faction && Locks.LockSystem.Chained(c);

    /// <summary>
    /// The character in <paramref name="slot"/> fights the looker or is fought by it (last tick's fights).
    /// </summary>
    static bool Fighting(ref Scan s, int slot)
    {
        if (s.Fights is not { } combat) return false;

        var prev = s.Table.Previous;
        int gen = prev[slot].Generation, selfGen = prev[s.Self].Generation;
        return combat.TargetOf(slot, gen) == (s.Self, selfGen) || combat.TargetOf(s.Self, selfGen) == (slot, gen);
    }

    /// <summary>
    /// Slot 125, "the looker regards it an enemy" (<c>FUN_14079c950</c>, docs/game/perception.md "Sense tags"; engine reading): one fighting the
    /// looker or fought by it, of any faction (the TEMP_ENEMY <c>AI::underMeleeAttack</c> writes, read for any squad; Meitou's scripted fights may
    /// pit one faction against itself); else never its own faction; hostility from the looker's faction to the one it is seen as (a disguise)
    /// without coexistence, with the freed rule, and for a slave also to its owner's faction, which is not the looker's (both tests); the squad
    /// memory's TEMP_ENEMY makes, TEMP_ALLY unmakes one; a contract's employer never is; a campaign assault's extra target always is.
    /// <paramref name="diplomat"/>: an enemy the perception update senses NEUTRAL (<c>FUN_1408580d0</c> over <c>FUN_140796240</c>, <b>Verified</b>
    /// by disassembly), one with diplomatic status (<see cref="CharacterFacts.DiplomaticStatus"/>): to a looker with the player whenever it is a
    /// Diplomat, to any other while it stands in its own faction's <c>biomes</c>; a TEMP_ENEMY tag does not change that.
    /// </summary>
    static bool Regards(ref Scan s, int slot, CharacterCold c, Vector3 at, out bool diplomat)
    {
        bool enemy = RegardsEnemy(ref s, slot, c, at);
        diplomat = enemy && CharacterFacts.DiplomaticStatus(c, at, s.Towns, !s.Human);
        return enemy;
    }

    /// <summary>
    /// Slot 125 as the perception update asks it (<see cref="Regards"/>; <c>FUN_1408580d0</c> passes the disguise flag set): a campaign assault's
    /// extra target always is one (<see cref="WarEnemy"/>, Meitou's reading of the package's sensing hook); else the one test
    /// (<see cref="CharacterFacts.RegardsEnemy(World, Dialogue.SquadMemory?, FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/>);
    /// a contract's employer and whom it regards as friendly never are (<see cref="EmployerSide"/>).
    /// </summary>
    static bool RegardsEnemy(ref Scan s, int slot, CharacterCold c, Vector3 at)
    {
        if (c.Faction == s.Faction || s.Cold is not { } me) return false;
        if (s.War.IsSet && WarEnemy(ref s, c, at)) return true;
        if (!CharacterFacts.RegardsEnemy(s.World, s.Memory, s.Relations, s.Self, me, slot, c, disguise: true)) return false;

        return !EmployerSide(ref s, slot, c);
    }

    /// <summary>
    /// <paramref name="c"/> is of the looker's contract employer's faction, or its hirer regards it as friendly (<see cref="HirerFriend"/>): the
    /// contract packages' sensing hooks take neither for an enemy.
    /// </summary>
    static bool EmployerSide(ref Scan s, int slot, CharacterCold c) => s.Employer >= 0 && c.Faction == s.Employer || HirerFriend(ref s, slot, c);

    /// <summary>
    /// The character that hired the looker's squad regards the one in <paramref name="slot"/> as friendly: slot 126 asked of the hirer with the
    /// disguise counted (<c>FUN_140291230</c>, <b>Verified</b>; <see cref="CharacterFacts.RegardsFriendly"/>). False without a hirer.
    /// </summary>
    static bool HirerFriend(ref Scan s, int slot, CharacterCold c) =>
        s.Hirer >= 0 && s.Table.Cold(s.Hirer) is { } hirer && CharacterFacts.RegardsFriendly(
            s.World, s.Memory, s.Relations,
            new CharacterId(s.Hirer, s.Table.Previous[s.Hirer].Generation), hirer,
            new CharacterId(slot, s.Table.Previous[slot].Generation), c, disguise: true);

    /// <summary>
    /// Slot 126 of the master squad on <paramref name="who"/> (<paramref name="c"/>; <c>FUN_1407923d0</c>, the rule of
    /// <see cref="CharacterFacts.RegardsFriendly"/> for an NPC owner): never when the master squad holds TEMP_ENEMY on the
    /// character, always with TEMP_ALLY or a love tag, else the master's faction is allied to the faction the character passes for:
    /// <c>FUN_1408569a0</c> asks with the disguise flag set, so a working uniform's faction stands in for its own in this last test
    /// (<c>FUN_1407c0520</c>, <see cref="Crime.ArrestSystem.SeenFaction"/>, <b>Verified</b>). Read by slot 125's obedient-slave rule
    /// (<see cref="CharacterFacts.RegardsEnemy(World, Dialogue.SquadMemory?, FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/>)
    /// and the leave-alone test's slave part (<see cref="LeaveAlone"/>).
    /// </summary>
    internal static bool MasterRegardsFriendly(
        World world, FactionRelations relations, Dialogue.SquadMemory? memory, Squad master, CharacterId who, CharacterCold c)
    {
        if (memory is not null)
        {
            var (tags, entry) = memory.Read(world, master.Id, who);
            if ((tags >> Dialogue.MemoryTag.TempEnemy & 1) != 0) return false;
            if ((tags >> Dialogue.MemoryTag.TempAlly & 1) != 0 || (entry?.Long & Dialogue.MemoryTag.LoveMask) is > 0) return true;
        }

        int seen = Crime.ArrestSystem.SeenFaction(c);
        return relations.Knows(master.Faction) && relations.Knows(seen) && relations.IsAlly(master.Faction, seen);
    }

    /// <summary>
    /// A looker's faction attacks a freed target on sight for the relations only below this default relation (<c>FUN_14079c950</c>: strictly below
    /// -30, Verified constant).
    /// </summary>
    public const int FreedHostility = -30;

    /// <summary>
    /// The counts of the pass (<c>FUN_1408593d0</c>): an entry tagged ENEMY whose character is not down, dead or carried adds to <c>numEnemies</c>
    /// (its squared distance kept in <see cref="SenseBlock.NearestEnemy"/> when nearer), one tagged NEUTRAL to <c>numNeutrals</c>. The enemies in a cage are counted apart as well (<see cref="SenseBlock.CagedEnemies"/>).
    /// </summary>
    static void Count(ref Scan s, in SenseEntry e, CharacterCold c)
    {
        if (CharacterFacts.Down(c) || c.Medical is { Dead: true }) return;

        if ((e.Tags & SenseTag.Enemy) != 0)
        {
            s.Block.Enemies++;
            if (c.IsImprisoned) s.Block.CagedEnemies++;

            var prev = s.Table.Previous;
            float d2 = Vector3.DistanceSquared(prev[e.Target].Position, prev[s.Self].Position);
            if (d2 < s.Block.NearestEnemy) s.Block.NearestEnemy = d2;
        }
        else if ((e.Tags & SenseTag.Neutral) != 0) s.Block.Neutrals++;
    }

    #endregion

    #region Sense decay

    /// <summary>
    /// The sense-age unit in seconds (<c>FUN_140852150</c>: game hours x 3600 / 33 x 0.5; <see cref="GiveUpSenseSeconds"/> = 12 of them).
    /// </summary>
    public const float SenseUnitSeconds = GiveUpSenseSeconds / 12;

    /// <summary>
    /// How long an unsensed entry lasts, in sense units (<c>SensoryData::decay</c> <c>FUN_140859010</c>, <b>Verified</b> literals): 30, 60 for some
    /// targets, 120 for a player character in the home.
    /// </summary>
    public const int SenseLifeUnits = 30, SenseLifeLongUnits = 60, SenseLifeHomeUnits = 120;

    /// <summary>
    /// How long an unsensed entry follows its character's real place, in sense units (<c>FUN_140859010</c>, <b>Verified</b> literals): 8 inside a
    /// building, 25 out of one.
    /// </summary>
    public const int FollowInsideUnits = 8, FollowOutsideUnits = 25;

    /// <summary>
    /// The long-term squad memory tags that keep an entry 60 units: intruder, stole from me, captor, killed my friend (mask 0x232).
    /// </summary>
    const uint LongSenseTags = 0x232;

    /// <summary>
    /// An entry not sensed this look (<c>SensoryData::decay</c> <c>FUN_140859010</c>, <b>Verified</b>): seen and heard cleared, its place follows the
    /// character's for <see cref="FollowInsideUnits"/> / <see cref="FollowOutsideUnits"/> sense units, and it is dropped (false) past
    /// <see cref="SenseLife"/>.
    /// </summary>
    static bool Decay(ref Scan s, ref SenseEntry e, int slot, CharacterCold c)
    {
        e.Seen = e.Heard = false;
        float age = ((long)s.Tick - e.Tick) * s.World.TickSeconds / SenseUnitSeconds;
        if (age < (s.Sight.BuildingOf(slot) is null ? FollowOutsideUnits : FollowInsideUnits))
            e.Place = s.Table.Previous[slot].Position;

        return age <= SenseLife(s.World, s.Relations, s.Memory, s.Cold!, slot, c);
    }

    /// <summary>
    /// The lifetime of a looker's entry of <paramref name="tc"/> in sense units (<c>FUN_140859010</c>, <b>Verified</b>): 120 when the looker's
    /// faction is real and <paramref name="tc"/> is a player character inside the looker's home building; 60 when it is fighting, the looker's squad
    /// remembers it as an intruder, thief, captor or friend killer, or it is the looker's faction's slave; else 30.
    /// </summary>
    static int SenseLife(World world, FactionRelations relations, Dialogue.SquadMemory? memory, CharacterCold cold, int t, CharacterCold tc)
    {
        var squad = cold.SquadId >= 0 ? world.Squads.Find(cold.SquadId) : null;
        bool real = !relations.Knows(cold.Faction) || !relations.Record(cold.Faction).NotReal;

        if (real && world.Players.Of(tc.Faction) is not null && squad?.HomeBuilding is { } home
            && world.Sight.BuildingOf(t) == home.Key)
        {
            return SenseLifeHomeUnits;
        }

        if (tc.InCombat || tc.SlaveState == 1 && tc.SlaveOwner == cold.Faction) return SenseLifeLongUnits;
        if (squad is not null && memory?.Find(world, squad.Id, world.Characters.IdOf(t)) is { } m && (m.Long & LongSenseTags) != 0)
            return SenseLifeLongUnits;

        return SenseLifeUnits;
    }

    #endregion

    #region Foe finders

    /// <summary>
    /// The attack goals' finders <see cref="FindFoe"/> runs for the AI's chooser (docs/game/ai-tasks.md "Combat goals").
    /// </summary>
    public enum FoeFinder : byte
    {
        /// <summary>
        /// 16 ATTACK_ENEMIES (<c>FUN_14059f3a0</c>): an enemy on sight (also the player's attack on sight, Hold's goal and the job).
        /// </summary>
        Enemies = 0,
        /// <summary>
        /// 21 ATTACK_ENEMIES_AND_NEUTRALS (<c>FUN_14059f720</c>): an enemy or a neutral on sight.
        /// </summary>
        EnemiesAndNeutrals = 1,
        /// <summary>
        /// 144 TERRITORIAL_AGGRESSION_BUT_DONT_LEAVE_HOME (<c>FUN_14059fd70</c>): an enemy in the home circle or the looker's building.
        /// </summary>
        Territory = 2,
        /// <summary>
        /// 34 ATTACK_TROUBLE_MAKERS (<c>FUN_14099baa0</c>): an enemy attacking an ally in the looker's town.
        /// </summary>
        TroubleMakers = 3,
        /// <summary>
        /// 41 ATTACK_ENEMIES_OF_MY_SLAVEMASTER (<c>FUN_14059ee50</c>): a sensed enemy of the slave's master (<see cref="FindMasterFoe"/>).
        /// </summary>
        MasterEnemies = 4,
    }

    /// <summary>
    /// The range within which a holding attacker not in combat mode still counts as fighting its target (<c>DAT_141685344</c>, 40).
    /// </summary>
    const float HoldDefenceRange = 40;

    /// <summary>
    /// The attack on sight (goal 16's finder <c>FUN_14059f3a0</c> and the stances' finders, docs/game/ai-tasks.md "Combat goals"): of the entries
    /// seen or heard at this look, the best by the target score (<see cref="Candidate"/>), ties to the lower slot. 144 with a home town takes the
    /// enemies it only remembers too (<c>FUN_14059fd70</c> tests neither seen nor heard, <b>Verified</b>); without one it does not
    /// (<c>FUN_14059fa70</c>, <b>Verified</b>).
    /// </summary>
    static void Pick(ref Scan s)
    {
        bool remembers = s.Finder == FoeFinder.Territory && s.Home.R2 != 0;
        var list = s.Block.EntryList;
        for (int k = 0; k < list.Count; k++)
        {
            var e = list[k];
            if ((e.Now || remembers && Remembered(ref s, e)) && s.Table.Cold(e.Target) is { } c) Candidate(ref s, e.Target, c);
        }
    }

    /// <summary>
    /// Whether an entry not sensed at this look still stands for an enemy the looker knows of: tagged enemy, not down or imprisoned (the finder's
    /// mask 4, 0x208), its character still there.
    /// </summary>
    static bool Remembered(ref Scan s, in SenseEntry e)
    {
        var prev = s.Table.Previous;
        return (e.Tags & (SenseTag.Enemy | SenseTag.Ko | SenseTag.Imprisoned)) == SenseTag.Enemy
            && (uint)e.Target < (uint)prev.Length && prev[e.Target].Alive && prev[e.Target].Generation == e.Generation;
    }

    /// <summary>
    /// The finder of an attack goal of an NPC the AI runs (16, 21, 144, 34; docs/game/ai-tasks.md "Combat goals"), for its chooser
    /// (<see cref="Ai.AiSystem"/>): of the characters its last look saw or heard (a player squad's shared sightings among them,
    /// <see cref="SharedSightings"/>; 144 with a home town and 34 those it still remembers as well), the best by the target score that the goal's
    /// own test takes (<see cref="Candidate"/> with the goal's stance: relations, tags, the post and path tests; 144 its home circle, 34 an attacker
    /// of an ally in its town). <see cref="CharacterId.None"/> (the factor 0) when there is none, when the look picks no fights (<see cref="AggroSettings.AttackOnSight"/> off) or the looker cannot pick one (a
    /// slave, no relations, no fighter). A pure read of the last looks and fights: any thread in the think.
    /// </summary>
    public CharacterId FindFoe(World world, int slot, FoeFinder finder, IReadOnlyDictionary<int, int>? pending = null)
    {
        var table = world.Characters;
        if (finder == FoeFinder.MasterEnemies) return FindMasterFoe(world, slot, pending);

        if (!Settings.AttackOnSight || (uint)slot >= (uint)_slots.Length || _slots[slot].Senses is not { } own
            || table.Cold(slot) is not { Medical: not null, SlaveState: not 1, Fighter.CanAttack: true } cold || !Relations.Knows(cold.Faction))
        {
            return CharacterId.None;
        }

        var war = cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { War.IsSet: true } assaulting ? assaulting.War : WarTargets.None;
        if (finder == FoeFinder.TroubleMakers) return FindTroubleMaker(world, slot, cold, own, war, pending);

        bool neutrals = finder == FoeFinder.EnemiesAndNeutrals;

        // As the look's own gate: no enemy faction about, no neutrals wanted, no war and no TEMP_ENEMY tag of its squad leave nothing to find.
        if (!(cold.Faction < _census.FactionCount && _census.HasEnemy(cold.Faction)) && !neutrals && !war.IsSet
            && !(Memory?.AnyTempEnemy(cold.SquadId) ?? false))
        {
            return CharacterId.None;
        }

        FoeScan(out var scan, world, slot, cold, war, finder, keepSenses: false);
        scan.Pending = pending;
        Pick(ref scan);

        return scan.Best >= 0 ? new CharacterId(scan.Best, table.Previous[scan.Best].Generation) : CharacterId.None;
    }

    /// <summary>
    /// 41 ATTACK_ENEMIES_OF_MY_SLAVEMASTER (finder <c>FUN_14059ee50</c>, <b>Verified</b>; docs/game/perception.md "Sense tags"): for a slave (state
    /// 1) whose master resolves (its squad), the entries of its senses with the master-enemy tag (bit 12: the master counts the character as an
    /// enemy, slot 125 from the master's side; here the master squad's leader's, <see cref="EnemyOfMaster"/>) and none of KO,
    /// imprisoned or crawling (bits 3, 9, 14); not of the slave's own squad, not a slave of the same owner; the best by the target score. The area
    /// test <c>FUN_140599f30</c> and the Hold post test <c>FUN_140598630</c> follow the look's (the area is not modelled). A pure read (any thread in
    /// the think).
    /// </summary>
    CharacterId FindMasterFoe(World world, int slot, IReadOnlyDictionary<int, int>? pending)
    {
        var table = world.Characters;
        var prev = table.Previous;

        if (slot >= _slots.Length || _slots[slot].Senses is not { } own
            || table.Cold(slot) is not { Medical: not null, SlaveState: 1, SlaveMaster: >= 0, Fighter.CanAttack: true } cold
            || world.Squads.Find(cold.SlaveMaster) is not { } master || !Relations.Knows(master.Faction))
        {
            return CharacterId.None;
        }

        FoeScan(out var scan, world, slot, cold, WarTargets.None, FoeFinder.MasterEnemies, keepSenses: false);
        scan.Pending = pending;

        foreach (var e in own.EntryList)
        {
            int t = e.Target;

            if ((e.Tags & (SenseTag.Ko | SenseTag.Imprisoned)) != 0 || (uint)t >= (uint)table.HighWater || t == slot || !prev[t].Alive
                || prev[t].Generation != e.Generation
                || table.Cold(t) is not { Medical.Incapacitated: false, IsImprisoned: false } c || c.Medical.Crawling && !c.InCombat
                || c.SquadId == cold.SquadId
                || c.SlaveState == 1 && c.SlaveOwner == cold.SlaveOwner || !EnemyOfMaster(world, master, c, t))
            {
                continue;
            }

            var id = new CharacterId(t, e.Generation);
            if (PursuitSystem.PathImpossible(cold, id, world.Tick)) continue;

            float d2 = Vector3.DistanceSquared(prev[t].Position, scan.Eye);
            float score = Score(ref scan, t, c, d2) ?? float.NegativeInfinity;
            if (!(score > scan.BestScore)) continue;

            (scan.Best, scan.BestD2, scan.BestScore) = (t, d2, score);
        }

        return scan.Best >= 0 ? new CharacterId(scan.Best, prev[scan.Best].Generation) : CharacterId.None;
    }

    /// <summary>
    /// Sense tag bit 12 (<c>FUN_1408580d0</c>, <b>Verified</b> by decompile): the slave's owner, a character, regards <paramref name="c"/> in
    /// <paramref name="slot"/> as an enemy (its slot 125 with the disguise flag set,
    /// <see cref="CharacterFacts.RegardsEnemy(World, Dialogue.SquadMemory?, FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/>).
    /// Meitou keeps the owner as its squad (<see cref="CharacterCold.SlaveMaster"/>), so the squad's leader asks: the squad memory and faction steps,
    /// which read the owner's squad and faction, answer as the owner's would. Last tick's table; none when the leader does not resolve.
    /// </summary>
    bool EnemyOfMaster(World world, Squad master, CharacterCold c, int slot)
    {
        var table = world.Characters;
        var lead = master.Leader;
        if ((uint)lead.Slot >= (uint)table.HighWater || table.Previous[lead.Slot].Generation != lead.Generation) return false;
        if (table.Cold(lead.Slot) is not { } owner) return false;

        return CharacterFacts.RegardsEnemy(world, Memory, Relations, lead.Slot, owner, slot, c, disguise: true);
    }

    /// <summary>
    /// 34 ATTACK_TROUBLE_MAKERS, "Law enforcer" (finder <c>FUN_14099baa0</c>, <b>Verified</b>; docs/game/ai-tasks.md "Combat goals"): nothing while
    /// the looker is in no town (its current town, <see cref="AiSystem.HeldStatusTown(Population.PopulationData, World, CharacterCold, Vector3)"/>). Pass 1, the entries of its senses tagged ENEMY and not KO (seen or heard or not): one in the same
    /// town whose current goal intends aggression (status +0xac, <see cref="Ai.TaskAggression.OfGoal"/>) or that its squad tagged AGGRESSOR. Pass 2,
    /// the entries tagged NEUTRAL and not KO: not law enforcement, trader or diplomat; military only when its squad's town is not this one and its
    /// faction does not own it (the town's resident factions are <b>Unknown</b>: the owner stands in); in the same town; not a slaver; intending
    /// aggression, tagged AGGRESSOR, or a bandit or an animal whose running task intends it (+0xa0); and attacking an ally or an innocent
    /// (<see cref="AttacksProtected"/>). The best by the target score, as the look's (the area test <c>FUN_140599f30</c> is not modelled). A pure
    /// read (any thread in the think).
    /// </summary>
    CharacterId FindTroubleMaker(World world, int slot, CharacterCold cold, SenseBlock own, WarTargets war, IReadOnlyDictionary<int, int>? pending)
    {
        if (Towns is not { } towns) return CharacterId.None;

        var table = world.Characters;
        var prev = table.Previous;
        var town = AiSystem.HeldStatusTown(towns, world, cold, prev[slot].Position);
        if (town.IsNone) return CharacterId.None;

        int owner = towns.FactionOfSite(town.Site);
        var fights = Combat ?? world.SystemOf<CombatSystem>();
        FoeScan(out var scan, world, slot, cold, war, FoeFinder.TroubleMakers, keepSenses: false);
        scan.Pending = pending;

        foreach (var e in own.EntryList)
        {
            int t = e.Target;
            bool enemy = (e.Tags & SenseTag.Enemy) != 0;
            if ((e.Tags & SenseTag.Ko) != 0 || !enemy && (e.Tags & SenseTag.Neutral) == 0 || (uint)t >= (uint)table.HighWater || !prev[t].Alive
                || prev[t].Generation != e.Generation || table.Cold(t) is not { Medical.Incapacitated: false, IsImprisoned: false } c)
            {
                continue;
            }

            var id = new CharacterId(t, e.Generation);
            bool aggressor = Memory is { } memory && cold.SquadId >= 0 && memory.HasShort(world, cold.SquadId, id, Dialogue.MemoryTag.Aggressor);
            bool intends = TaskAggression.OfGoal(c) > 0;

            if (!enemy)
            {
                if (c.NpcClass is FundamentalType.LawEnforcement or FundamentalType.Trader or FundamentalType.Diplomat) continue;

                if (c.NpcClass == FundamentalType.Military
                    && (c.Faction == owner || world.Squads.Find(c.SquadId)?.Ai?.Town == town.Site && town.Site >= 0))
                {
                    continue;
                }

                if (!Threatens(world, fights, slot, cold, c, t, e.Generation)) continue;
            }
            else if (!intends && !aggressor) continue;

            if (AiSystem.HeldStatusTown(towns, world, c, prev[t].Position) != town || PursuitSystem.PathImpossible(cold, id, world.Tick))
                continue;

            float d2 = Vector3.DistanceSquared(prev[t].Position, scan.Eye);
            float score = Score(ref scan, t, c, d2) ?? float.NegativeInfinity;
            if (!(score > scan.BestScore)) continue;

            (scan.Best, scan.BestD2, scan.BestScore) = (t, d2, score);
        }

        return scan.Best >= 0 ? new CharacterId(scan.Best, prev[scan.Best].Generation) : CharacterId.None;
    }

    /// <summary>
    /// <c>FUN_14099b820</c> (<b>Verified</b>), 34's pass-2 test and the NPC turret gunner's last pass: the neutral <paramref name="c"/> in
    /// <paramref name="slot"/> is no slaver; its current goal intends aggression, <paramref name="looker"/>'s squad tags it AGGRESSOR, or it is a
    /// bandit or an animal whose running task intends it; and it attacks one the looker protects (<see cref="AttacksProtected"/>). The area test
    /// <c>FUN_140599f30</c> is not modelled.
    /// </summary>
    internal bool Threatens(World world, CombatSystem? fights, int l, CharacterCold looker, CharacterCold c, int slot, int generation)
    {
        if (c.NpcClass == FundamentalType.Slaver) return false;

        var id = new CharacterId(slot, generation);
        bool aggressor = Memory is { } memory && looker.SquadId >= 0 && memory.HasShort(world, looker.SquadId, id, Dialogue.MemoryTag.Aggressor);
        bool bandit = c.NpcClass == FundamentalType.Bandit || c.Fighter?.IsAnimal == true;
        if (!(TaskAggression.OfGoal(c) > 0 || aggressor || TaskAggression.OfTask(c) > 0 && bandit)) return false;

        return AttacksProtected(world, fights, l, looker, c, slot, generation);
    }

    /// <summary>
    /// 34's pass-2 victim test (<c>FUN_14099b820</c>, <b>Verified</b>): the neutral <paramref name="attacker"/> in <paramref name="slot"/> has the
    /// victim as its target, is not knocked out or playing dead and is in combat mode, or holds position with the victim within
    /// <see cref="HoldDefenceRange"/> (<c>FUN_1405c92d0</c>: the attacker's own mode and target, not the victim's); and the victim is the looker's
    /// ally (its own faction or an allied one) or an <see cref="Innocent"/>.
    /// </summary>
    bool AttacksProtected(World world, CombatSystem? fights, int l, CharacterCold looker, CharacterCold attacker, int slot, int generation)
    {
        var table = world.Characters;

        if (fights is null || attacker.Medical is { Incapacitated: true } or { PlayingDead: true }
            || fights.TargetOf(slot, generation) is not { Slot: >= 0 } v || (uint)v.Slot >= (uint)table.HighWater
            || table.Previous[v.Slot].Generation != v.Generation || table.Cold(v.Slot) is not { } victim)
        {
            return false;
        }

        // FUN_1405c92d0: the attacker is in combat mode, or holds position (CharStats +0x12b) with the victim within 40 of it.
        if (!attacker.InCombat
            && !((attacker.Orders & CharacterOrders.Hold) != 0
                && Vector3.Distance(table.Previous[slot].Position, table.Previous[v.Slot].Position) < HoldDefenceRange))
        {
            return false;
        }

        if (victim.Faction == looker.Faction || Relations.Knows(victim.Faction) && Relations.IsAlly(looker.Faction, victim.Faction))
            return true;

        return Innocent(world, l, looker, attacker, v.Slot, victim);
    }

    /// <summary>
    /// The innocent victim of 34's pass 2 (<c>FUN_14099b820</c>, <b>Verified</b>): not a slaver or bandit by NPC class, no bounty of the looker's
    /// faction, no crime of its own in progress (Character +0x148, <c>committingCrime</c>: <see cref="CharacterCold.Pending"/>); then the attacker's
    /// faction is a bandit one or not real, or else the victim does not regard the looker as an enemy (the victim's slot 125 with the disguise flag
    /// set) and is no animal or slave. So the police defend a stranger from bandits. <paramref name="l"/> and <paramref name="v"/> are the looker's
    /// and the victim's slots.
    /// </summary>
    internal bool Innocent(World world, int l, CharacterCold looker, CharacterCold attacker, int v, CharacterCold victim)
    {
        if (victim.NpcClass is FundamentalType.Slaver or FundamentalType.Bandit || Crime.CrimeSystem.BountyWith(world, v, looker.Faction) >= 1
            || victim.Pending is not null)
        {
            return false;
        }

        if (Relations.Knows(attacker.Faction)
            && Relations.Record(attacker.Faction) is { NotReal: true } or { FundamentalType: FundamentalType.Bandit })
        {
            return true;
        }

        bool hatesLooker = CharacterFacts.RegardsEnemy(world, Memory, Relations, v, victim, l, looker, disguise: true);
        return !hatesLooker && victim.Fighter?.IsAnimal != true && victim.NpcClass != FundamentalType.Slave;
    }

    /// <summary>
    /// Takes <paramref name="c"/> in <paramref name="slot"/> as the scan's best target when the finder's tests pass (<see cref="Targetable"/>,
    /// <see cref="TakenAsEnemy"/>, the area, path and home tests) and its target score beats the best so far.
    /// </summary>
    static void Candidate(ref Scan s, int slot, CharacterCold c)
    {
        ref readonly var other = ref s.Table.Previous[slot];
        if (!Targetable(ref s, slot, c) || !TakenAsEnemy(ref s, slot, c)) return;

        // The attack-on-sight area test (FUN_140599f30) of the finders 16, 21 and 144.
        if (s.Finder != FoeFinder.TroubleMakers && !InAttackArea(ref s, slot, other.Position)) return;

        // One it found no path to lately is never picked (isPathImpossible in the attack-on-sight finder's score, docs/game/combat.md "Target
        // score"): else a guard shut in with its enemy (a cage, a locked room) takes it as target again every look and never turns on anyone it can
        // reach.
        if (s.Cold is { } looker && PursuitSystem.PathImpossible(looker, new CharacterId(slot, other.Generation), (long)s.Tick))
            return;

        // 144 takes only an enemy within its home (InTerritory).
        if (s.Finder == FoeFinder.Territory && !InTerritory(ref s, slot, other.Position)) return;

        // The target score (Combat.TargetScore; Taunt and Passive weigh in there), after the Hold post test for a holding looker. Strictly better
        // only, so a tie keeps the lower slot.
        float d2 = Vector3.DistanceSquared(other.Position, s.Eye);
        float score = Score(ref s, slot, c, d2) ?? float.NegativeInfinity;
        if (!(score > s.BestScore)) return;

        s.Best = slot;
        s.BestD2 = d2;
        s.BestScore = score;
    }

    /// <summary>
    /// The candidate's own gates: a standing character not carried or caged, not an owned slave the looker may not fight, not staying low inside
    /// a building.
    /// </summary>
    static bool Targetable(ref Scan s, int slot, CharacterCold c)
    {
        // The finders' tag filter drops the KO bit, which a carried character has too (FUN_1408580d0 sets it from FUN_1407d1440: down or carried,
        // Verified): one that came round on a shoulder is nobody's target, its carrier's neither.
        if (!c.CarriedBy.IsNone) return false;

        // A caged prisoner is nobody's target, an owned slave nobody's but its owner's enemies' (engine choice: the original's sensed-list filter is
        // not decoded; town cages hold enemies of their guards, and slaves of a hostile faction, such as Heng's Outlaws, stand among them). The
        // territorial finder (144, FUN_14059fd70, Verified) skips a slave only when the looker's faction is allied with its owner.
        if (c is not { Medical.Incapacitated: false, IsImprisoned: false }) return false;

        if (c.SlaveState == 1
            && (s.Finder == FoeFinder.Territory
                ? s.Relations.Knows(c.SlaveOwner) && s.Relations.IsAlly(s.Faction, c.SlaveOwner)
                : !IsEnemy(s.Relations, s.Faction, c.SlaveOwner)))
        {
            return false;
        }

        // The attack-on-sight finder (FUN_14059f3a0, Verified) skips a target whose posture is not 0 (staying low or crawling) while it stands inside
        // a building. A chained slave of the looker's own faction takes the slave test instead (dropped while enslaved, a target once escaped);
        // Meitou has no chain flag, so state 1 stands for it.
        return !(c.Medical?.Prone == true && s.Sight.BuildingOf(slot) is not null && !(c.SlaveState == 1 && c.SlaveOwner == s.Faction));
    }

    /// <summary>
    /// Whether the finder takes the candidate for an enemy, as the finders read the look's tags: ENEMY is slot 125 as the look asks it
    /// (<see cref="RegardsEnemy(ref Scan, int, CharacterCold, Vector3)"/>) unless diplomatic status makes it NEUTRAL; 21 takes NEUTRAL too (a
    /// neutral faction, not one the squad tags TEMP_ALLY, which slot 126 makes ALLY), never a contract's employer. Both finders then drop a target
    /// whose real faction the looker's own table coexists with, whatever made it an enemy (<c>FUN_14059f3a0</c>, <c>FUN_14059f720</c>,
    /// <b>Verified</b> by decompile: <c>FUN_1406b23c0</c> on the target's vfunc 0x58 faction after the tag filter); then the finders' own campaign
    /// and unique-platoon gates (<see cref="FinderDrops"/>).
    /// </summary>
    static bool TakenAsEnemy(ref Scan s, int slot, CharacterCold c)
    {
        ref readonly var other = ref s.Table.Previous[slot];
        if (c.Faction == s.Faction || EmployerSide(ref s, slot, c)) return false;

        bool enemy = RegardsEnemy(ref s, slot, c, other.Position);
        bool taken = s.Finder == FoeFinder.EnemiesAndNeutrals
            ? enemy || !TempAlly(ref s, slot, other.Generation) && IsNeutral(s.Relations, s.Faction, Crime.ArrestSystem.SeenFaction(c))
            : enemy && !CharacterFacts.DiplomaticStatus(c, other.Position, s.Towns, !s.Human);
        if (!taken || s.Relations.Knows(c.Faction) && s.Relations.Coexists(s.Faction, c.Faction)) return false;

        return !FinderDrops(ref s, c);
    }

    /// <summary>
    /// The looker's squad tags the character in <paramref name="slot"/> TEMP_ALLY.
    /// </summary>
    static bool TempAlly(ref Scan s, int slot, int generation) =>
        s.Squad >= 0 && s.Memory is { } memory && memory.HasShort(s.World, s.Squad, new CharacterId(slot, generation), Dialogue.MemoryTag.TempAlly);

    /// <summary>
    /// The finders' gates after the sense tags (<b>Verified</b> by decompile and disassembly). 16 (<c>FUN_14059f3a0</c>) skips a member of a campaign
    /// still marching (<see cref="CharacterFacts.MarchingToCampaign"/>; its global override <c>DAT_142133f54</c> has no writer, <b>Observed</b>) and
    /// a member of a unique platoon (<see cref="CharacterFacts.UniquePlatoon"/>). The leave-alone test that 21 (<c>FUN_14059f720</c>) and the
    /// sensed-enemy finder (<c>FUN_14059fa70</c>) call is also the target score's, so every finder gets it there (<see cref="Score"/>).
    /// </summary>
    static bool FinderDrops(ref Scan s, CharacterCold c) =>
        s.Finder == FoeFinder.Enemies && (CharacterFacts.MarchingToCampaign(s.World, c) || CharacterFacts.UniquePlatoon(s.World, s.Towns?.Db, c));

    /// <summary>
    /// The area test of the attack-on-sight finders (<c>FUN_140599f30</c>, <b>Verified</b>): a target in the looker's own building passes; else the
    /// AI's area by manoeuvre mode (<see cref="Orders.InArea"/>); outside it a target still passes while it fights the looker.
    /// </summary>
    static bool InAttackArea(ref Scan s, int slot, Vector3 at)
    {
        if (s.World.Sight.BuildingOf(s.Self) is { } own && s.World.Sight.BuildingOf(slot) == own) return true;
        if (Orders.InArea(s.Cold!.Manoeuvre, s.Eye, s.Cold.CentreOfMovement, at)) return true;

        return s.Combat?.StateOf(new CharacterId(slot, s.Table.Previous[slot].Generation)) is { TargetSlot: var target } && target == s.Self;
    }

    /// <summary>
    /// Territorial (144, <c>FUN_14059fd70</c>, <b>Verified</b>): without a home circle anyone; else one within the circle, or outside it in the
    /// looker's own building.
    /// </summary>
    static bool InTerritory(ref Scan s, int slot, Vector3 at) =>
        s.Home.R2 == 0 || Vector2.DistanceSquared(new Vector2(at.X, at.Z), s.Home.Centre) < s.Home.R2
        || s.World.Sight.BuildingOf(s.Self) is { } inside && s.World.Sight.BuildingOf(slot) == inside;

    /// <summary>
    /// The attack-on-sight score of <paramref name="c"/> in <paramref name="slot"/> (goal 16's finder picks by <c>FUN_14059e300</c>); null when
    /// dropped.
    /// </summary>
    static float? Score(ref Scan s, int slot, CharacterCold c, float d2)
    {
        ref readonly var other = ref s.Table.Previous[slot];
        if (s.Cold is { } npc && s.World.ResidentLeash.Refuses(s.World, s.Table.Previous, npc, slot, shopsOnly: true))
            return null;

        var fight = s.Combat?.StateOf(new CharacterId(slot, other.Generation)) ?? CombatSlot.Fresh(other.Generation);
        if (s.Cold is { } chooser && (TargetScore.SparesSlave(chooser, c) || TargetScore.SparesAlly(s.Relations, chooser, c)))
            return null;

        // The leave-alone test gates the whole score (FUN_14059e300 -> FUN_1408569a0, Verified).
        var kit = new LeaveAlone.Kit(s.Relations, s.Memory, s.Combat);
        if (s.Cold is { } looker && LeaveAlone.Spares(s.World, kit, s.Self, looker, slot, c)) return null;

        if (s.HoldPost && !Orders.HoldPost(s.Eye, s.HoldPoint, other.Position, other.Velocity, other.Yaw, c.Medical!.Crawling
            || fight.AttackTech >= 0, c.InCombat))
        {
            return null;
        }

        var candidate = new TargetCandidate
        {
            Staggered = fight.StumbleClip >= 0 && (int)s.Tick < fight.StunUntil,
            Attackers = (s.Combat?.AttackerCount(s.World, slot) ?? 0) + (s.Pending is { } pending ? pending.GetValueOrDefault(slot) : 0),
            Taunt = (c.Orders & CharacterOrders.Taunt) != 0,
            Passive = (c.Orders & CharacterOrders.Passive) != 0,
            Distance = MathF.Sqrt(d2),
            Fighting = c.InCombat,
            Gunner = c.Gunning is not null,
            Crippled = c.Medical!.Crawling || c.Medical.Maimed || c.Fighter is not { CanAttack: true },
            Peaceful = !c.InCombat && !IsEnemy(s.Relations, c.Faction, s.Faction),
            GettingUp = CharacterFacts.GettingUp(c, (long)s.Tick),
        };

        // No player range clamp: only the in-fight chooser sets the clamp flag of FUN_14059e300 (param_7), every goal finder and the look pass 0
        // (Verified), so the attack-on-sight look reaches beyond 400.
        float? score = TargetScore.Score(candidate, false, s.Hold, s.Prone, s.Animal, s.Cold?.Manoeuvre ?? ManoeuvreMode.RoamFar);
        return s.World.TargetScoreFilters.Pass(s.World, s.Self, slot, TargetChoiceKind.Look, candidate, score);
    }

    /// <summary>
    /// A campaign assault's extra enemy (<see cref="WarTargets"/>): of the target faction, or with <c>Everyone</c> the characters
    /// <c>Package_WarAssault</c>'s sensing hook takes (<c>FUN_14028a3f0</c>, <b>Verified</b>): not of the looker's faction, no animal, of a faction
    /// that is real and not a bandit one (the faction's <c>fundamental type</c> 8, not the character's class), and in no town or in the assault's
    /// target town (no distance test).
    /// </summary>
    static bool WarEnemy(ref Scan s, CharacterCold c, Vector3 at)
    {
        var war = s.War;
        if (!war.IsSet || c.Faction == s.Faction) return false;
        if (c.Faction == war.Faction) return true;

        if (!war.Everyone || c.Fighter?.IsAnimal == true || !s.Relations.Knows(c.Faction)
            || s.Relations.Record(c.Faction) is { NotReal: true } or { FundamentalType: FundamentalType.Bandit })
        {
            return false;
        }

        if (s.Towns is not { } towns) return true;

        var town = AiSystem.HeldStatusTown(towns, s.World, c, at);
        return town.IsNone || town == war.Town;
    }

    /// <summary>
    /// Neither an ally (nor the same faction) nor hostile, and not a faction the looker's coexists with (one way, FUN_14059f720 over FUN_1406b23c0,
    /// Verified): whom ATTACK_ENEMIES_AND_NEUTRALS adds to the enemies.
    /// </summary>
    public static bool IsNeutral(FactionRelations relations, int mine, int theirs) =>
        relations.Knows(theirs) && !relations.IsAlly(mine, theirs) && !relations.IsHostile(mine, theirs) && !relations.Coexists(mine, theirs);

    /// <summary>
    /// Whether a looker of faction <paramref name="mine"/> takes a sensed character of <paramref name="theirs"/> for an attack-on-sight target by the
    /// relations: hostile mine to theirs (-30 or lower) and <paramref name="mine"/>'s own <c>coexistence</c> does not list <paramref name="theirs"/>
    /// (<c>FUN_14059f3a0</c> over <c>FUN_1406b23c0</c>, which reads only the looker's table, <b>Verified</b>; the sense tag does not read
    /// coexistence, docs/game/perception.md). Same faction and allies are never hostile.
    /// </summary>
    public static bool AttacksOnSight(FactionRelations relations, int mine, int theirs) =>
        relations.Knows(theirs) && relations.IsHostile(mine, theirs) && !relations.Coexists(mine, theirs);

    /// <summary>
    /// Whether the factions are enemies in either direction's coexistence sense: hostile mine to theirs and neither lists the other in
    /// <c>coexistence</c>. Engine choice for the systems that have no looker (trade, crime, flight, fights far away, targets of a fight already on):
    /// the original's attack on sight reads the looker's side only (<see cref="AttacksOnSight"/>).
    /// </summary>
    public static bool IsEnemy(FactionRelations relations, int mine, int theirs) =>
        relations.Knows(theirs) && relations.IsHostile(mine, theirs) && !relations.Coexists(mine, theirs) && !relations.Coexists(theirs, mine);

    #endregion

    #region The player's attack on sight

    /// <summary>
    /// Registers the job 16 with the decision step (Hold's goal 16 is the chooser's own list entry, <see cref="Ai.AiSystem.HoldGoalOf"/>).
    /// </summary>
    void IDecisionOwner.RegisterSources(DecisionSystem decisions) => decisions.RegisterJob(Data.Gameplay.Ai.TaskType.AttackEnemies, new AttackJob(this));

    /// <summary>
    /// The job 16 Attacking enemies of a character's list (Shift with an attack; it runs with the jobs switch off, docs/game/ai-tasks.md
    /// "Perma-jobs") as the decision step's contributor: its finder is goal 16's, <c>FUN_14059f3a0</c> (<see cref="FindFoe"/> with
    /// <see cref="FoeFinder.Enemies"/>: the character's last look and its squad's shared sightings, a holder's post test), asked at the look and again
    /// right before the start; the row's desire is 0 while Passive, sneaking outside a fight or not standing (<see cref="WantsToAttack"/>). The enemy
    /// is attacked on row 16 as the job. The fight's end asks a decision.
    /// </summary>
    sealed class AttackJob(AggroSystem owner) : IJobSource
    {
        /// <summary>
        /// Runs while its fight is the job's; else may run with the row's desire, free of another fight, a flight, a cage and a turret, and an enemy
        /// the finder takes.
        /// </summary>
        public DecisionCheck CanRun(World world, int slot, int k)
        {
            var table = world.Characters;
            var cold = table.Cold(slot)!;

            if (!world.Decisions.ExtraRuns(world, slot)
                && cold.Running is { Source: TaskSource.Job, Row: Data.Gameplay.Ai.TaskType.AttackEnemies } run && run.Job == k
                && run.Runs((CharacterTask)table.Next[slot].Task))
            {
                return DecisionCheck.Runs;
            }

            if (!WantsToAttack(cold)) return DecisionCheck.No("desire 0 (Passive, sneaking or not standing)");
            if (cold is not { InCombat: false, Fleeing: false, IsImprisoned: false, Gunning: null }) return DecisionCheck.No("busy");

            return owner.FindFoe(world, slot, FoeFinder.Enemies).IsNone ? DecisionCheck.No("no enemy sighted") : DecisionCheck.Run;
        }

        /// <summary>
        /// Attacks the enemy the finder takes now, as the job.
        /// </summary>
        public void Start(World world, int slot, int k)
        {
            var table = world.Characters;
            var targetId = owner.FindFoe(world, slot, FoeFinder.Enemies);
            if (!table.TryResolveNext(targetId, out _)) return;

            world.Defer(new AttackOrder([table.IdOf(slot)], targetId)
            {
                Tick = world.Tick + 1, Source = TaskSource.Job, Job = k, Cause = "an attack job of its list",
            });
            owner.Started++;
        }
    }

    /// <summary>
    /// The score of a 16 entry, a loaded one's in the second list and Attack All's in the queue (<c>FUN_14060fd80</c>, <b>Verified</b>): row 16's
    /// desire (<see cref="WantsToAttack"/>: 1, else 0) times its finder's value (<c>FUN_14059f3a0</c>: 1 with an enemy taken, else 0;
    /// <see cref="AttackEntryPick"/>).
    /// </summary>
    internal float AttackEntryScore(World world, int slot) =>
        WantsToAttack(world.Characters.Cold(slot)!) && !AttackEntryPick(world, slot).IsNone ? 1 : 0;

    /// <summary>
    /// Whether 16 entry <paramref name="order"/> can start: out of a cage, with an enemy the finder takes (row 16's plan fights the finder's pick,
    /// not the saved hand) that the melee row can fight (<see cref="CombatSystem.CanEngage"/>; an animal's 227 nobody in a cage, state 78); else its
    /// plan fails and it waits. An animal farther than 227 reaches (state 41) walks there first, as its plan does. The queue's front replaces
    /// whatever runs (<c>addOrder</c> asks a replan, whose update ends the running task and plans the front from its start, <c>FUN_1405d20d0</c>,
    /// <c>FUN_140511130</c>, <b>Verified</b>); a loaded entry in the second list starts as the job 16
    /// does (<see cref="AttackJob"/>), free of another fight, a flight and a turret.
    /// </summary>
    internal OrderCheck AttackEntryCheck(World world, int slot, OrderEntry order)
    {
        var cold = world.Characters.Cold(slot)!;
        if (cold.IsImprisoned) return OrderCheck.Blocked();
        if (cold.OrderQueue.Front != order && cold is not { InCombat: false, Fleeing: false, Gunning: null }) return OrderCheck.Blocked();

        var foe = AttackEntryPick(world, slot);
        bool fights = !foe.IsNone && !(SquadRegistry.IsAnimal(cold) && world.Characters.Cold(foe.Slot) is { IsImprisoned: true })
            && CombatSystem.CanEngage(world, slot, foe, world.Tick, finder: true);

        return fights ? OrderCheck.Run : OrderCheck.Blocked();
    }

    /// <summary>
    /// Row 16's finder for a 16 entry: goal 16's (<see cref="FindFoe"/> with <see cref="FoeFinder.Enemies"/>).
    /// </summary>
    internal CharacterId AttackEntryPick(World world, int slot) => FindFoe(world, slot, FoeFinder.Enemies);

    /// <summary>
    /// Whether one of the player's characters has Hold's attack on sight: Hold adds goal 16 (standing order 12, <see cref="Ai.AiSystem.HoldGoalOf"/>),
    /// whose desire (<c>AI::scoreAttackEnemies</c>) is 0 while sneaking outside a fight, Passive or not standing. Its targets pass the Hold post test
    /// (<see cref="Orders.HoldPost"/>).
    /// </summary>
    static bool HoldsGround(CharacterCold? cold) => cold is not null && Orders.Holding(cold) && WantsToAttack(cold);

    /// <summary>
    /// Row 16's desire (<c>AI::scoreAttackEnemies</c>) above 0: not Passive, not sneaking outside a fight, standing.
    /// </summary>
    static bool WantsToAttack(CharacterCold cold) =>
        (cold.Orders & CharacterOrders.Passive) == 0 && ((cold.Orders & CharacterOrders.Sneak) == 0 || cold.InCombat)
            && cold.Medical is { Prone: false };

    /// <summary>
    /// Whether one of the player's characters looks for enemies like an NPC: it has the job 16 "Attacking enemies", its jobs switch lets that job
    /// run (always, unless every job is off: <see cref="Production.PermaJobs.SwitchLets(World, CharacterCold, Data.Gameplay.Ai.TaskType)"/>) and
    /// the row's desire (<see cref="WantsToAttack"/>). Whether its sighting is attacked is the chooser's (<see cref="AttackJob"/>: its orders, goals
    /// and higher jobs first).
    /// </summary>
    static bool HuntsEnemies(World world, CharacterCold cold) =>
        WantsToAttack(cold) && Production.PermaJobs.SwitchLets(world, cold, Data.Gameplay.Ai.TaskType.AttackEnemies)
            && Production.PermaJobs.IndexOf(cold, Data.Gameplay.Ai.TaskType.AttackEnemies) >= 0;

    #endregion

    #region Decide

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a sighting: <c>Target</c> is the enemy, <c>Amount</c> the distance.
    /// </summary>
    public const int SightEffect = 1;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a hostile looker's exposure of a sneaker: <c>Target</c> is the sneaker, <c>Amount</c> its
    /// <see cref="StealthExposure"/>.
    /// </summary>
    public const int ExposureEffect = 2;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a sleeper that nearly woke at a sneaking player-side character's noise: <c>Target</c> is the sneaker (event
    /// <see cref="AlmostWokeUpEvent"/>).
    /// </summary>
    public const int AlmostWokeEffect = 3;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a package's sensing hook tagging a character in the looker's squad memory: <c>Target</c> is the character,
    /// <c>Amount</c> the short-term tag (<see cref="Dialogue.MemoryTag"/>).
    /// </summary>
    public const int TagEffect = 4;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a hearing check that reached the stealth XP step: <c>Source</c> the listener, <c>Target</c> the heard
    /// character, <c>Amount</c> 1 when it was heard (<c>FUN_1408c7330</c>).
    /// </summary>
    public const int HearingXpEffect = 5;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a sensed character the looker's passing-by assault adds to its target set (<c>Target</c>;
    /// <see cref="Ai.Blackboard.AssaultTargets"/>).
    /// </summary>
    public const int AssaultTargetEffect = 6;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of the perception update clearing a short-term tag on a sensed character in the looker's squad memory:
    /// <c>Target</c> is the character, <c>Amount</c> the tag (<see cref="EnemyUnlessHeld"/>).
    /// </summary>
    public const int UntagEffect = 7;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a look of a squad that shares its sightings: <c>Source</c> and <c>Target</c> the looker, its sightings in
    /// its slot (<see cref="Slot.SharedSeen"/>).
    /// </summary>
    public const int SharedPassEffect = 8;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of a look that found a threat where the one before left none (<see cref="SenseBlock.ThreatRose"/>):
    /// <c>Source</c> and <c>Target</c> the looker, whose alert voice it is (<see cref="Alert"/>).
    /// </summary>
    public const int AlertEffect = 9;

    /// <summary>
    /// The dialogue event a sleeper says when it nearly wakes at a sneaking player (ALMOST_WOKE_UP, docs/game/dialogue.md).
    /// </summary>
    public const int AlmostWokeUpEvent = 47;

    /// <summary>
    /// How long a watcher stays on a sneaker's list after its last look (<c>FUN_1408586d0</c>: entries older than 4 s are dropped, Verified literal).
    /// </summary>
    public const float WatcherSeconds = 4;

    /// <summary>
    /// The fights started since the last <see cref="TakeLog"/> (<see cref="AggroSettings.RecordLog"/>).
    /// </summary>
    readonly List<AggroEntry> _log = [];

    /// <summary>
    /// The fights started since the last <see cref="TakeLog"/> (with <see cref="AggroSettings.RecordLog"/>).
    /// </summary>
    public IReadOnlyList<AggroEntry> Log => _log;

    /// <summary>
    /// Takes the log (the host, between ticks).
    /// </summary>
    public AggroEntry[] TakeLog()
    {
        AggroEntry[] all = [.. _log];
        _log.Clear();
        return all;
    }

    /// <summary>
    /// Commits one effect of the look, by its kind.
    /// </summary>
    public void Apply(World world, in Effect e)
    {
        switch (e.Kind)
        {
            case ExposureEffect:
                Expose(world, e);
                break;
            case HearingXpEffect:
                HearingXp(world, e.Source, e.Target, ((int)e.Amount & 2) != 0, ((int)e.Amount & 1) != 0);
                break;
            case AlmostWokeEffect:
                world.Defer(new Dialogue.DialogueEvent(world.Characters.IdOf(e.Source), world.Characters.IdOf(e.Target), AlmostWokeUpEvent)
                {
                    Tick = world.Tick + 1,
                });
                break;
            case AssaultTargetEffect:
                AddAssaultTarget(world, e);
                break;
            case TagEffect:
                Tag(world, e);
                break;
            case UntagEffect:
                Untag(world, e);
                break;
            case SightEffect:
                TakeSighting(world, e);
                break;
            case SharedPassEffect:
                SharePass(world, e.Source);
                break;
            case AlertEffect:
                Alert(world, e.Source);
                break;
        }
    }

    /// <summary>
    /// The alert voice of the character in <paramref name="slot"/>, whose sense pass found a threat to it or its faction where the pass before
    /// left none (the end of <c>FUN_14085a070</c>, <b>Verified</b>: an animal's <c>VO_Creature_Alert</c>; the host plays it for animals only).
    /// Serial phases only.
    /// </summary>
    static void Alert(World world, int slot) => world.EmitSound(SoundKind.Alert, slot, world.Characters.Next[slot].Position);

    /// <summary>
    /// An <see cref="ExposureEffect"/>: the sneaker keeps the highest exposure any looker gave it this tick, and a looker that noticed it goes on
    /// its watcher list.
    /// </summary>
    static void Expose(World world, in Effect e)
    {
        if (world.Characters.Cold(e.Target) is not { } sneaker) return;

        var level = (StealthExposure)(int)e.Amount;
        if (sneaker.StealthExposureTick != world.Tick || level > sneaker.StealthExposure)
            sneaker.StealthExposure = level;

        sneaker.StealthExposureTick = world.Tick;
        if (level >= StealthExposure.Noticed) Watch(world, sneaker, world.Characters.IdOf(e.Source), level);
    }

    /// <summary>
    /// A <see cref="SharedPassEffect"/>: the look ages its squad's shared sightings and adds what it saw (<see cref="SharedSightings.Pass"/>).
    /// </summary>
    void SharePass(World world, int slot)
    {
        if (world.Characters.Cold(slot) is not { } cold || SharedSquadOf(world, cold) is not { } squad) return;

        _shared.Pass(world, squad, world.Characters.IdOf(slot), _slots[slot].SharedSeen ?? []);
    }

    /// <summary>
    /// An <see cref="AssaultTargetEffect"/>: the looker's passing-by assault adds the sensed character to its target set.
    /// </summary>
    static void AddAssaultTarget(World world, in Effect e)
    {
        if (world.Characters.Cold(e.Source) is { SquadId: >= 0 } member
            && world.Squads.Find(member.SquadId)?.Ai is { CurrentClass: PackageClass.PassingAssault } board)
        {
            board.AssaultTargets.Add(world.Characters.IdOf(e.Target));
        }
    }

    /// <summary>
    /// A <see cref="TagEffect"/>: the looker's squad memory tags the sensed character, both still alive.
    /// </summary>
    void Tag(World world, in Effect e)
    {
        if (Memory is { } memory && world.Characters.Cold(e.Source) is { SquadId: >= 0 } looker && world.Characters.Next[e.Source].Alive
            && world.Characters.Next[e.Target].Alive)
        {
            memory.Flag(world, looker.SquadId, world.Characters.IdOf(e.Target), (int)e.Amount);
        }
    }

    /// <summary>
    /// An <see cref="UntagEffect"/>: the looker's squad memory drops the short-term tag on the sensed character.
    /// </summary>
    void Untag(World world, in Effect e)
    {
        if (Memory is { } memory && world.Characters.Cold(e.Source) is { SquadId: >= 0 } looker)
            memory.ClearShort(looker.SquadId, world.Characters.IdOf(e.Target), (int)e.Amount);
    }

    /// <summary>
    /// A <see cref="SightEffect"/>: a character with a mind, NPC or player-faction, and its squad mates are asked to think (a replan trigger, engine
    /// stand-in for the original's chooser on every AI update); nothing for one without a mind.
    /// </summary>
    void TakeSighting(World world, in Effect e)
    {
        var table = world.Characters;
        int i = e.Source, t = e.Target;
        if (!table.Next[t].Alive || table.Cold(t) is not { Medical.Incapacitated: false }) return;

        // The chooser decides by its goals and jobs (docs/game/ai-tasks.md "Combat goals"): the sighting only asks it, and the squad mates that share
        // it, to think at the next tick (AiMind.Replan), where the attack goals' finders (FindFoe; a player character's Hold goal 16 and job 16) and
        // the rest of its goals are weighed.
        if (table.Cold(i)?.Ai is not { } minded) return;

        minded.Replan = true;
        AskMates(world, table, i, t);
    }

    /// <summary>
    /// One hearing check's stealth XP for the heard character (<c>FUN_1408c7330</c>, <b>Verified</b> amounts; docs/game/character-stats.md "Stealth
    /// (heard check)"): 2 when the listener regards the heard as an enemy, 2 more when the heard is in the listener's home, x20 when heard, times the
    /// exposure factor, which then falls x0.7. Nothing for one down, carried or in a bed or cage (the factor still falls). The XP is added to
    /// <see cref="CharacterCold.HearingXp"/> for <see cref="BodySystem"/> to pay. Not gated to the player's faction (the original has no such test
    /// here; only the sneak update that resets the factor is).
    /// </summary>
    static void HearingXp(World world, int listener, int target, bool enemy, bool heard)
    {
        var table = world.Characters;
        if (table.Cold(target) is not { Stats: not null, Medical: { } medical } cold) return;

        float amount = XpService.HearingAmount(enemy, InListenersHome(world, listener, target, cold) || cold.SlaveState == 1, heard);
        if (medical.Dead || medical.Incapacitated || !cold.CarriedBy.IsNone || cold.InSomething != Locks.HeldState.None)
            amount = 0;

        cold.HearingXp += amount * cold.StealthFactor;
        cold.StealthFactor *= XpService.HearingFactorDecay;
    }

    /// <summary>
    /// The home rule of the stealth XP (<c>FUN_140857500</c> at its end, <b>Observed</b>): the heard character stands in the building that is the
    /// listener's squad's home and is not using anything (in a bed or cage), unless the building is public and the squad's byte <c>+0xe8</c> (meaning
    /// <b>Unknown</b>, read as clear) is clear; the original then falls back on the heard being a slave (status 1), which the caller adds.
    /// </summary>
    static bool InListenersHome(World world, int listener, int target, CharacterCold heard)
    {
        if (heard.InSomething != Locks.HeldState.None || world.Sight.BuildingOf(target) is not { } building
            || world.Characters.Cold(listener) is not { } lc || world.Squads.Find(lc.SquadId) is not { } squad)
        {
            return false;
        }

        return Crime.CrimeSystem.HomeKey(squad) == building && !world.Fixtures.IsPublic(building);
    }

    /// <summary>
    /// Puts <paramref name="looker"/> on the sneaker's watcher list at <paramref name="level"/> (or updates it) and drops lapsed entries.
    /// </summary>
    static void Watch(World world, CharacterCold sneaker, CharacterId looker, StealthExposure level)
    {
        var list = sneaker.Watchers ??= [];
        long lapse = world.Tick - (long)MathF.Ceiling(WatcherSeconds / world.TickSeconds);
        list.RemoveAll(w => w.Tick < lapse || w.Looker == looker);
        list.Add(new StealthWatcher(looker, level, world.Tick));
    }

    /// <summary>
    /// The looker's squad mates are asked to think, not to attack: a mate within twice its own range R of the target that has a mind and is not
    /// fighting thinks at the next tick (engine replan trigger); its attack goals read its own senses (<see cref="FindFoe"/>), which hold a player
    /// squad's shared sightings (<see cref="SharedSightings"/>). A squad is asked once in a look's turn, whoever of it sees what: in a fight somebody
    /// of a big squad sights an enemy on every tick, and every mate would choose anew on every tick.
    /// </summary>
    void AskMates(World world, CharacterTable table, int slot, int target)
    {
        var squad = table.Cold(slot)!.SquadId >= 0 ? world.Squads.Find(table.Cold(slot)!.SquadId) : null;
        if (squad is null || world.Tick < squad.SightingQuietUntil) return;

        squad.SightingQuietUntil = world.Tick + world.Every(Settings.ScanEveryTicks);
        var at = table.Next[target].Position;

        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int s) || s == slot) continue;

            var cold = table.Cold(s)!;
            float r = 2 * RangeOf(cold, Settings.SightRange);
            if (Vector3.DistanceSquared(table.Next[s].Position, at) > r * r) continue;

            if (cold.Ai is { } mate && !cold.InCombat) mate.Replan = true;
        }
    }

    /// <summary>
    /// A fight an attack or protect goal of the AI started (<see cref="Ai.AiSystem"/>'s serial step, docs/game/ai-tasks.md "Combat goals"): counted
    /// with this system's fights and logged (<see cref="AggroSettings.RecordLog"/>; nobody joined with it). Serial phases only.
    /// </summary>
    internal void GoalFight(World world, int slot, int target)
    {
        var table = world.Characters;
        var id = table.IdOf(slot);
        var targetId = table.IdOf(target);
        Started++;

        if (Settings.RecordLog)
        {
            _log.Add(new AggroEntry(world.Tick, id, targetId, table.Cold(slot)!.Faction, table.Cold(target)!.Faction,
                Vector3.Distance(table.Next[slot].Position, table.Next[target].Position)));
        }
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> would attack <paramref name="target"/> had it sensed it itself: its own look's gates (a slave
    /// and a faction without relations pick no fight) and its attack-on-sight finder (<see cref="Candidate"/>: the relations, a holder's post test).
    /// Serial phases only. Also the probe's (<c>crime</c>: the squad mates that would attack a character), which may ask before the first tick.
    /// </summary>
    internal bool Takes(World world, int slot, CharacterCold cold, int target, CharacterCold targetCold)
    {
        if (cold.SlaveState == 1 || !Relations.Knows(cold.Faction)) return false;

        // Asked before the slots hold the character (no tick's Schedule yet): take the table as the next Schedule will.
        if ((uint)slot >= (uint)_slots.Length) Sync(world);

        var war = cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { War.IsSet: true } assaulting ? assaulting.War : WarTargets.None;
        FoeScan(out var scan, world, slot, cold, war, FoeFinder.Enemies, keepSenses: false);
        Candidate(ref scan, target, targetCold);
        return scan.Best == target;
    }

    /// <summary>
    /// Fighting; for a character the decision step does not decide also treating (a medic looks for no fight) or resting (not an AI's sleeper). A
    /// player character's look is offered to the step whatever its task (its orders, goals and jobs decide, docs/game/ai-tasks.md "Precedence").
    /// </summary>
    static bool Busy(CharacterCold? cold, byte task) =>
        task == (byte)CharacterTask.Attack || cold is null
        || !DecisionSystem.Decides(cold) && (task == (byte)CharacterTask.Treat || task == (byte)CharacterTask.Rest && !AiSleeper(cold));

    /// <summary>
    /// A character the AI put to bed or sat down (<see cref="Ai.AiBehaviour.Sleep"/>, <see cref="Ai.AiBehaviour.Sit"/>): unlike one resting by order,
    /// it can be roused into a fight.
    /// </summary>
    static bool AiSleeper(CharacterCold? cold) => cold?.Ai is { Behaviour: AiBehaviour.Sleep or AiBehaviour.Sit };

    #endregion

    #region Chase give-up and stand down

    /// <summary>
    /// No give-up before this many game seconds of a chase: the original's 5 game minutes (<c>ChaseMode</c>, Verified literal; 1 game hour = 1200/11
    /// s).
    /// </summary>
    public const float GiveUpGateSeconds = 5f / 60 * 1200 / 11;

    /// <summary>
    /// A target unsensed for longer than this is given up: the original's 12 sense-age units of hours x 3600 / 33 x 0.5 (<c>FUN_140852150</c>), i.e.
    /// 24 s.
    /// </summary>
    public const float GiveUpSenseSeconds = 24;

    /// <summary>
    /// A chaser within this of where it last sensed an unsensed target gives it up (the original's squared 3600, Verified literal).
    /// </summary>
    public const float GiveUpReach = 60;

    /// <summary>
    /// The chase age in sense-age units past which the plan is reset every tick (<c>FUN_14033a800</c>, Verified literal 60: 1.1 game hours).
    /// </summary>
    public const float ChaseResetSenseUnits = 60;

    /// <summary>
    /// Every tick, serial: an NPC's chase is given up by the original's rule (<see cref="Chase"/>) and, its fight over, it stands down.
    /// </summary>
    public void SlowWorld(World world)
    {
        var table = world.Characters;
        SyncSlots(table);   // characters spawned this tick (nothing reads _census after Act)
        if (!Settings.AttackOnSight) return;

        var next = table.Next;
        var stepping = world.AllStepping;
        for (int k = 0; k < stepping.Length; k++)
        {
            int i = stepping[k];
            ref var n = ref next[i];
            if (!n.Alive) continue;

            var cold = table.Cold(i)!;

            // The player's characters never give up a chase (the original's gate: the chaser's faction is not the player's); after a fight they are
            // decided again (the decision step).
            if (DecisionSystem.Decides(cold)) continue;

            ref var s = ref _slots[i];

            if (n.Task == (byte)CharacterTask.Attack)
            {
                s.Tracked = true;
                Chase(world, table, i, ref s, cold);
                continue;
            }

            s.ChaseStart = -1;

            if (!s.Tracked)
            {
                s.Task = n.Task;   // the routine to go back to after a fight
                continue;
            }

            s.Tracked = false;
            StandDown(world, i, ref n, in s, cold);
        }
    }

    /// <summary>
    /// A tracked NPC whose fight is over (idle, standing, out of combat mode) goes back to its routine: a follow row whose fight was its step
    /// follows again, else the routine it had before the fight is taken up again.
    /// </summary>
    static void StandDown(World world, int i, ref CharacterHot n, in Slot s, CharacterCold cold)
    {
        var table = world.Characters;
        if (cold.Medical is { Incapacitated: true } || cold.InCombat || n.Task != (byte)CharacterTask.Idle || DecisionSystem.Ordered(cold))
            return;   // down (it wakes into wandering), busy with something else, or held by its order

        // A follow row whose fight was a step of it follows again under the row (as the decision step does for the characters it decides); else
        // the routine is taken up again as the fight's own end (a step: the provenance stays).
        if (MovementSystem.FightStepOver(table, i, cold) && MovementSystem.FollowAgain(world, i, cold)) return;

        TaskStart.Stand(table, i);
        TaskStart.Step(table, i, (CharacterTask)(s.Task is (byte)CharacterTask.Wander or (byte)CharacterTask.Follow or (byte)CharacterTask.Idle ? s.Task
            : s.Task == (byte)CharacterTask.GoTo ? (byte)CharacterTask.Idle : (byte)CharacterTask.Wander));
        n.TaskTime = 0;
    }

    /// <summary>
    /// The original's chase give-up (<c>ChaseMode</c>, docs/game/combat.md "Leaving a fight"), read from the chaser's sense entry of its target:
    /// after <see cref="GiveUpGateSeconds"/> of a chase, a target with no entry is given up, and one its last look did not sense when the entry is
    /// older than <see cref="GiveUpSenseSeconds"/> or the chaser stands within <see cref="GiveUpReach"/> of the entry's place. The chaser stops and
    /// says so to the target (event 60 GIVE_UP_CHASE). Engine choice: the original tests this only in its path chase (fight state 11), Meitou in
    /// every running chase (<see cref="CharacterCold.CombatRunning"/>), since how the original lets go on open ground is Unknown.
    /// </summary>
    void Chase(World world, CharacterTable table, int i, ref Slot s, CharacterCold cold)
    {
        var next = table.Next;

        if (!cold.CombatRunning || Combat?.StateOf(table.IdOf(i)) is not { TargetSlot: >= 0 and var t } st || t >= table.HighWater || !next[t].Alive
            || next[t].Generation != st.TargetGeneration || table.Cold(t) is { Medical.Incapacitated: true })
        {
            s.ChaseStart = -1;
            return;
        }

        if (s.ChaseStart < 0) s.ChaseStart = world.Tick;
        if ((world.Tick - s.ChaseStart) * world.TickSeconds < GiveUpGateSeconds) return;

        // Past 60 sense-age units (1.1 game hours) of chase the plan is reset on every tick while it goes on (FUN_14033a800).
        if ((world.Tick - s.ChaseStart) * world.TickSeconds > ChaseResetSenseUnits * SenseUnitSeconds) ResetPlan(cold);

        SenseEntry entry = default;
        bool known = s.Senses is { } senses && senses.TryGet(new CharacterId(t, next[t].Generation), out entry);
        if (known && entry.Now) return;

        var here = new Vector2(next[i].Position.X, next[i].Position.Z);

        // Engine choice: a runner within GiveUpReach of the chaser itself has not got away, though a look missed it (a chaser running past it has it
        // at its back); a sneaker has.
        if (Vector2.DistanceSquared(here, new Vector2(next[t].Position.X, next[t].Position.Z)) < GiveUpReach * GiveUpReach
            && (table.Cold(t)!.Orders & CharacterOrders.Sneak) == 0)
        {
            return;
        }

        if (known && (world.Tick - entry.Tick) * world.TickSeconds <= GiveUpSenseSeconds
            && Vector2.DistanceSquared(here, new Vector2(entry.Place.X, entry.Place.Z)) >= GiveUpReach * GiveUpReach)
        {
            return;
        }

        s.ChaseStart = -1;
        ResetPlan(cold);   // the caller ends the task and resets the AI task system (FUN_14034ca40:36-48): the next think plans afresh

        // The original fires event 60 before that reset, so the orders its line gives (DA 7's walk home) are wiped with the rest (#1709).
        world.Defer(new StopCommand([table.IdOf(i)]) { Tick = world.Tick + 1 });
        world.Defer(new Dialogue.DialogueEvent(table.IdOf(i), table.IdOf(t), 60) { Tick = world.Tick + 1, ResetsPlan = true });
    }

    /// <summary>
    /// The AI task system's reset (<c>FUN_1405074a0</c>, <b>Verified</b>): the order queue, the second list, the pending steps and the current goal
    /// go (<see cref="PlayerOrders.Wipe"/>), so the next think chooses again; an order's chase (an arrest's) leaves with its order.
    /// </summary>
    static void ResetPlan(CharacterCold cold) => PlayerOrders.Wipe(cold);

    #endregion

    #region Hash

    /// <summary>
    /// Hashes the live relation table (once a deed changed it), the slots and the fights started.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(Relations.Changes);
        if (Relations.Changes > 0) HashRelations(ref hasher);

        hasher.Add(_size);
        for (int i = 0; i < _size; i++) HashSlot(ref hasher, _slots[i]);

        hasher.Add(Started);
        _shared.Hash(ref hasher);
    }

    /// <summary>
    /// Hashes the relation table: every pair, the ranks and trusts set, and the wars.
    /// </summary>
    void HashRelations(ref StateHasher hasher)
    {
        int n = Relations.Count;

        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++) hasher.Add(Relations.Get(a, b));

        for (int a = 0; a < n; a++)
        {
            if (Relations.Rank(a) is var rank and not 0)
            {
                hasher.Add(a);
                hasher.Add(rank);
            }
        }

        for (int a = 0; a < n; a++)
        {
            if (Relations.GlobalTrust(a) is var trust and not 0)
            {
                hasher.Add(a);
                hasher.Add(trust);
            }

            for (int b = 0; b < n; b++)
            {
                if (Relations.AtWar(a, b))
                {
                    hasher.Add(a);
                    hasher.Add(b);
                }
            }
        }

        if (Relations.ClanCount > 0 || Relations.Treaties.Count > 0) HashClans(ref hasher);
    }

    /// <summary>
    /// Hashes the clans' rows (every faction's view of each, its wars, the clan's trust and rank) and the treaties, which a single player's game has
    /// none of.
    /// </summary>
    void HashClans(ref StateHasher hasher)
    {
        int n = Relations.Count;
        hasher.Add(Relations.ClanCount);
        for (int clan = n; clan < Relations.Total; clan++)
        {
            for (int a = 0; a < n; a++)
            {
                hasher.Add(Relations.Get(a, clan));
                hasher.Add(Relations.AtWar(a, clan) ? 1 : 0);
                hasher.Add(Relations.GlobalTrustOf(clan, a));
                hasher.Add(Relations.RankOf(clan, a));
            }
        }

        hasher.Add(Relations.Treaties.Count);
        foreach (var ((a, b), treaty) in Relations.Treaties.OrderBy(t => t.Key))
        {
            hasher.Add(a);
            hasher.Add(b);
            hasher.Add((int)treaty);
        }
    }

    /// <summary>
    /// Hashes one slot: its chase, senses, spot meters and hearing memory (the meters and memory only while it has any).
    /// </summary>
    static void HashSlot(ref StateHasher hasher, in Slot s)
    {
        hasher.Add(s.Generation);
        hasher.Add(s.Tracked);
        hasher.Add(s.Task);
        if (s.ChaseStart >= 0) hasher.Add(s.ChaseStart);   // only while a chase runs

        s.Senses?.Hash(ref hasher);

        if (s.Spots is { } spots)   // only while a looker has meters, so worlds without sneakers hash as before
        {
            foreach (var p in spots)
            {
                hasher.Add(p.Target);
                hasher.Add(p.Generation);
                hasher.Add(p.Value);
            }
        }

        if (s.Heard is { Count: > 0 } heard)   // only while a listener remembers a hearing check or an alarm
        {
            foreach (var h in heard.InOrder())
            {
                hasher.Add(h.Target);
                hasher.Add(h.Generation);
                hasher.Add(h.Checked);
                hasher.Add(h.AlarmUntil);
                hasher.Add(h.Heard);
            }
        }
    }

    #endregion
}
