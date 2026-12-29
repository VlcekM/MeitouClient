using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Bashing doors (Task_BashDoor, docs/game/locks.md "Bash door"; docs/simulation.md "Cages, beds and locks"). An NPC attacking a target inside a
/// building shut by locked doors (<see cref="FixtureRegistry.IsShut"/>), itself outside, bashes the building's main door when the original's planner
/// does (<see cref="DoorPlan"/>): it walks there and swings. A walker stopped by a locked door unlocks its own or bashes another's on its way
/// (<see cref="StartDoorWay"/>). Each swing (<c>FUN_14029d690</c>, <b>Observed</b>) takes 0.015 x clamp(2 x blunt + 0.5 x
/// cut, 20, 60) off the door's construction progress (1 when whole), an animal's damage at a quarter; at 0 the door breaks: broken, unlocked and
/// opening, so the building opens for paths and the attacker's pursuit carries on.
/// </summary>
public sealed partial class LockSystem
{
    /// <summary>
    /// Ticks between looks for attackers whose target is shut in (engine choice).
    /// </summary>
    public const int BashCheckTicks = 30;
    /// <summary>
    /// The cycle length used when the host gives none (worlds without the animation data).
    /// </summary>
    public const float DefaultBashClipSeconds = 1.5f;
    /// <summary>
    /// Where in the clip's cycle a blow lands (<c>Task_BashDoor</c> update <c>FUN_140348c10</c>, <b>Verified</b>: the blow fires when the
    /// <c>stonemine</c> progress crosses 0.6).
    /// </summary>
    public const float BashBlowProgress = 0.6f;
    /// <summary>
    /// Game seconds one <c>stonemine</c> cycle takes (the clip's length over its record's play speed; set by the host from the animation data). A
    /// human basher's blow lands at 0.6 of every cycle, the first at 0.6 into the first (the task starts with its previous progress at 1). An animal
    /// swings its own attack clip instead (<see cref="BashBlowLands"/>).
    /// </summary>
    public float BashClipSeconds { get; set; } = DefaultBashClipSeconds;

    /// <summary>
    /// How far into an animal's own attack clip it restarts (<c>Task_BashDoor</c>, <b>Verified</b> <c>FUN_140348c10</c>: it restarts the clip once
    /// its progress reads past 0.98, double <c>0x1416c0b90</c>); a human's looping <c>stonemine</c> has no restart.
    /// </summary>
    public const float AnimalRestartProgress = 0.98f;

    /// <summary>
    /// Advances a basher's clip phase (<see cref="CharacterCold.BashTime"/>, seconds into the cycle) by <paramref name="dt"/>; true on the tick the
    /// phase crosses <see cref="BashBlowProgress"/>. An animal swings its own attack technique's clip (<see cref="CombatSystem.AnimalBashSeconds"/>,
    /// <c>FUN_140887420</c>) and restarts it at <see cref="AnimalRestartProgress"/>.
    /// </summary>
    public bool BashBlowLands(CharacterCold c, long tick, float dt)
    {
        c.BashSwing = tick;
        float own = Combat?.AnimalBashSeconds(c) ?? 0;
        bool lands = own > 0 ? BlowLands(c.BashTime, dt, own, out float phase, AnimalRestartProgress * own)
                : BlowLands(c.BashTime, dt, BashClipSeconds, out phase);
        c.BashTime = phase;
        return lands;
    }

    /// <summary>
    /// One step of a swing cycle: the blow lands when the phase crosses 0.6 of the clip (<paramref name="cycle"/>); the phase wraps at
    /// <paramref name="period"/> (the clip's length unless given).
    /// </summary>
    internal static bool BlowLands(float phase, float dt, float cycle, out float next, float period = 0)
    {
        if (period <= 0) period = cycle;
        float blowAt = BashBlowProgress * cycle, t = phase + dt;
        next = t >= period ? t - period : t;
        return phase < blowAt && t >= blowAt;
    }

    /// <summary>
    /// How far out from the leaf the basher walks to (engine choice: a walk goal on the outside; arriving is <see cref="DoorPlan.AtDoor"/>).
    /// </summary>
    public const float BashStandOff = 12;
    /// <summary>
    /// How near the stand spot by a door a lock worker counts as there.
    /// </summary>
    public const float DoorWorkReach = 20;
    /// <summary>
    /// The gap (distance minus both radii) within which a character ahead of the basher stops it (<c>FUN_14033d690</c>).
    /// </summary>
    public const float BashBlockGap = 10;

    /// <summary>
    /// Whose attack targets the bashers follow (null: no bashing, as in worlds without combat).
    /// </summary>
    internal CombatSystem? Combat { get; set; }
    /// <summary>
    /// The blow formulas' constants (null: every swing does the minimum, 20).
    /// </summary>
    internal CombatConstants? CombatConstants { get; set; }

    /// <summary>
    /// Every basher: the doors it smashes are found every check (with a combat system); each one walks to its door, stops when the door no longer
    /// needs it, and swings.
    /// </summary>
    void Bashers(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        if (Combat is not null && world.Beat(BashCheckTicks, TickPhases.BashCheck))
        {
            _gateGraph = null;
            FindBashers(world);
        }

        foreach (int s in table.Slots(ColdColumn.Bashing))
        {
            // The bashes follow the fights; a way through a door (StartDoorWay) runs without them too.
            if (!next[s].Alive || table.Cold(s) is not { Bashing: { } doorId } c || Combat is null && c.DoorWay is null) continue;
            if (c.BashWall)
            {
                Smash(world, s, c, doorId);
                continue;
            }

            BashDoor(world, next, s, c, doorId);
        }
    }

    /// <summary>
    /// One basher at its door: it stops on a door broken, open or unlocked, walks there, faces it and swings; a breaking blow ends the task.
    /// </summary>
    void BashDoor(World world, Span<CharacterHot> next, int s, CharacterCold c, string doorId)
    {
        var table = world.Characters;
        var door = world.Fixtures.Find(doorId);
        if (c.DoorWay is not null)
        {
            DoorWayStep(world, next, s, c, door);
            return;
        }

        // The task itself ends on a broken door or one open or opening and reads no lock (FUN_140348c10); a planner NPC's plan is dropped once
        // its door is unlocked and the planner would open it (72) instead (see PlanDropped).
        if (door is null || world.Offline.StructureProtected(door.Owner, c) || door.DoorBroken
            || door.Motion is DoorMotion.Open or DoorMotion.Opening || PlanDropped(world, door, c)
                || c.Medical is { Incapacitated: true } || (!c.BashOrdered && !c.BashErrand && next[s].Task != (byte)CharacterTask.Attack)
                        || world.Fixtures.DoorSpotOf(door) is not { } spot)
        {
            StopBashing(table, s, c);
            return;
        }

        if (DrawForBash(c)) return;   // 6 Equipping weapon, the first step of the bash's plan

        var stand = door.IsGate ? GateStandSpot(Regions, door.Building, spot, next[s].Position) : StandSpot(door, spot);
        bool there = door.IsGate ? GatePlan.AtGate(next[s], spot) : DoorPlan.AtDoor(next[s], spot);
        if (!there && c.BashOrdered)
        {
            // An ordered smash walks by its order's own goal; a new order (another task) ends it.
            if (next[s].Task != (byte)CharacterTask.GoTo) StopBashing(table, s, c);
            return;
        }

        if (!there)
        {
            WalkToDoor(world, next, s, c, stand, spot.Foot, door.IsGate);
            return;
        }

        if ((next[s].Flags & (ushort)MoveFlags.AnyPath) != 0)
        {
            next[s].Flags = (ushort)(next[s].Flags & ~(ushort)MoveFlags.AnyPath);
            next[s].PathCursor = 0;
            c.PathRequest = 0;
        }

        var face = new Vector2(spot.Centre.X, spot.Centre.Z) - Flat(next[s].Position);
        if (face.LengthSquared() > 1e-4f) next[s].Yaw = StrictMathF.Atan2(face.X, face.Y);

        if (UnlocksOwn(door, c, TargetOf(world, s)))
        {
            UnlockOwn(world, s, c, door);
            return;
        }

        // Someone in the way: the task is impossible (the plan fails; an NPC looks again at the next check).
        if (InTheWay(world, s, face) || door.IsGate && ThreatStops(world, s, c))
        {
            StopBashing(table, s, c);
            return;
        }

        if (c.BashOrdered && next[s].Task == (byte)CharacterTask.GoTo) AtWork(world, s);
        else if (c.BashErrand && c.DoorWay is null && next[s].Task == (byte)CharacterTask.GoTo) TaskStart.Stand(table, s);

        // Every update in reach books Burglary against the door's owner, before the blow, for any basher (Task_BashDoor, shared by rows
        // 81/123/226/272/287/290, locks.md).
        if (Crimes is not null && door.Owner >= 0 && door.Owner != c.Faction)
            Crimes.SetPending(world, s, Crime.CrimeCode.Burglary, door.Owner, CharacterId.None, Crime.CrimeSystem.MinTimer);

        if (c.BashTime < 0) c.BashTime = 0;
        if (!BashBlowLands(c, world.Tick, world.TickSeconds)) return;

        // A break's only sound is the door's Break (Task_BashDoor posts no unlock sound), played by the host's door sounds.
        if (Hit(world, door, c))
        {
            world.Fixtures.Touch(door);
            StopBashing(table, s, c);
        }
    }

    /// <summary>
    /// Whether <paramref name="c"/> unlocks <paramref name="door"/> instead of bashing it: a whole door of its own faction that is effectively
    /// locked. The planner's way through a locked door for its owner is row 78 Unlocking door (effect !54, list B 70 <c>isObjectMine</c> and 57 at
    /// the door), then 72 / 122 open it (docs/game/locks.md "Doors"); a locked door is shut for the owner's paths too until then. Not to reach an
    /// animal (<paramref name="target"/>): a locked gate that pens a beast in (Mourn's Great White Gorillo behind the Tech Hunters' Ancient Lab gate,
    /// #645) is not opened to fight it (engine choice; the original's planner is not known to make this exception, <b>Unknown</b>).
    /// </summary>
    static bool UnlocksOwn(Fixture door, CharacterCold c, CharacterCold? target) =>
        !c.BashOrdered && !door.DoorBroken && door.Owner >= 0 && door.Owner == c.Faction && door.Lock is { EffectivelyLocked: true }
        && target?.Fighter?.IsAnimal != true;

    /// <summary>
    /// The character the basher in <paramref name="s"/> fights, null for none.
    /// </summary>
    CharacterCold? TargetOf(World world, int s)
    {
        var table = world.Characters;
        if (Combat?.StateOf(table.IdOf(s)) is not { TargetSlot: >= 0 and var t } || t >= table.HighWater) return null;

        return table.Cold(t);
    }

    /// <summary>
    /// One tick of an owner at its locked door: the lock is worked for <see cref="LockWorkSeconds"/> (Task_UnlockDoor, 0.3 per game second), then
    /// cleared with the unlock sound and the door starts opening (row 122 / 72, <see cref="UnlockAndOpen"/>), and the pursuit carries on. Others
    /// standing at the leaf do not stop the work (the bash's ray test is Task_BashDoor's own).
    /// </summary>
    void UnlockOwn(World world, int s, CharacterCold c, Fixture door)
    {
        if (c.BashTime < 0) c.BashTime = 0;
        c.BashTime += world.TickSeconds;
        StampLockWork(world, c, c.BashTime, locking: false);
        if (c.BashTime < LockWorkSeconds) return;

        UnlockAndOpen(world, s, c, door);
        StopBashing(world.Characters, s, c);
    }

    /// <summary>
    /// A basher not at its door walks there (the pursuit leaves a basher alone); a failed path ends it, and a fighter that needs a house's door open
    /// (<see cref="PursuitSystem.PlansThroughDoors"/>) and has no way to it gives its target up (<see cref="PursuitSystem.GiveUp"/>): the next check
    /// would send it to the same door again.
    /// </summary>
    void WalkToDoor(World world, Span<CharacterHot> next, int s, CharacterCold c, Vector2 stand, float foot, bool gate)
    {
        var table = world.Characters;

        // Walk there (the pursuit leaves a basher alone); a failed path ends it.
        if ((next[s].Flags & (ushort)MoveFlags.AnyPath) == 0)
        {
            if (c.BashTime < 0)
            {
                bool fights = !gate && !c.BashOrdered && !c.BashErrand;
                StopBashing(table, s, c);
                if (fights && Combat?.StateOf(table.IdOf(s)) is { TargetSlot: >= 0 } st)
                {
                    c.PathFailed = false;   // the walk to the door failed, not one to a target
                    if (PursuitSystem.PlansThroughDoors(c, st))
                        PursuitSystem.GiveUp(world, c, new CharacterId(st.TargetSlot, st.TargetGeneration));
                }

                return;
            }

            next[s].Mode = MoveStart.Start(c);
            AskDoorWalk(ref next[s], c, stand, foot);
        }
    }

    /// <summary>
    /// Asks the walk to a door's stand spot at the height of the leaf's foot (<see cref="DoorSpot.Foot"/>): the door can be up a ramp or on another
    /// floor than the walker. Asked once (<see cref="CharacterCold.BashTime"/> -1); arriving resets it.
    /// </summary>
    static void AskDoorWalk(ref CharacterHot n, CharacterCold c, Vector2 stand, float foot)
    {
        (n.Goal, n.Flags, c.BashTime) = (stand, (ushort)(n.Flags | (ushort)MoveFlags.NeedPath), -1);
        (c.GoalHeight, c.GoalHeightAt) = (foot, stand);
    }

    /// <summary>
    /// A planner basher's door stands unlocked and closed: the planner replans, and only an aggressive character (desire over 72's 1, a bandit) still
    /// bashes it, no animal (<see cref="DoorPlan.BashDesire"/>).
    /// </summary>
    bool PlanDropped(World world, Fixture door, CharacterCold c) =>
        !c.BashOrdered && !c.BashErrand && door.Lock is not { EffectivelyLocked: true }
        && DoorPlan.BashDesire(world, Combat, c, door, door.Position) <= 1;

    /// <summary>
    /// Whether a fight's basher at a gate or wall is attacked: rows 123, 290 and 272 need no melee threat in reach (list B's
    /// <c>!iAmBeingMeleeAttacked immediate</c>), and the plan step tests a running task's list B too (<c>FUN_14050d970</c>, <b>Verified</b>), so the
    /// bash ends and the next check plans none (<see cref="GatePlan"/>). An order's or an errand's bash is left to its owner.
    /// </summary>
    bool ThreatStops(World world, int s, CharacterCold c) =>
        !c.BashOrdered && !c.BashErrand && Combat is { } combat && CharacterFacts.ImmediateThreat(combat, world, s);

    /// <summary>
    /// Whether <paramref name="c"/> is on its fight's way through a door or wall: it walks there or bashes it for its fight, not for an order, an
    /// errand or a walk of its own. An NPC's chase out of a shut house (<see cref="StartDoorWay"/>, 60's 80 and 287) counts.
    /// </summary>
    internal static bool BashesForFight(in CharacterHot n, CharacterCold c) =>
        c is { InCombat: true, Bashing: not null, BashOrdered: false }
        && (c.DoorWay is null ? !c.BashErrand : !c.IsPlayer && n.Task == (byte)CharacterTask.Attack);

    /// <summary>
    /// The door construction progress (material units) one point of <see cref="BlowDamage"/> takes off (<c>DoorStuff::vfunc_62</c>).
    /// </summary>
    public const float ProgressPerDamage = 0.015f;

    /// <summary>
    /// A blow's damage to a door (<c>FUN_14029d690</c>): clamp(2 x blunt + 0.5 x cut, 20, 60), an animal's packet at a quarter first
    /// (<c>FUN_140348c10</c>).
    /// </summary>
    public static float BlowDamage(float cut, float blunt, bool animal)
    {
        float scale = animal ? 0.25f : 1;
        return Math.Clamp(2 * blunt * scale + 0.5f * cut * scale, 20, 60);
    }

    /// <summary>
    /// One swing at a door (<c>FUN_14029d690</c>): true when it broke the door.
    /// </summary>
    bool Hit(World world, Fixture door, CharacterCold c)
            => Damage(world, door, Packet(world, c) is var (cut, blunt, animal) ? BlowDamage(cut, blunt, animal) : 20);

    /// <summary>
    /// The cut and blunt damage of a basher's blow (its weapon's or fists' packet) and whether it is an animal's; null without the combat constants
    /// (every swing then does the minimum).
    /// </summary>
    public (float Cut, float Blunt, bool Animal)? Packet(CharacterCold c) => Packet(null, c);

    /// <summary>
    /// As <see cref="Packet(CharacterCold)"/>, adding the fitted prosthetics' <c>unarmed damage bonus</c> when <paramref name="world"/> is set and
    /// <see cref="World.LimbUnarmedDamageFix"/> is on.
    /// </summary>
    public (float Cut, float Blunt, bool Animal)? Packet(World? world, CharacterCold c)
    {
        if (CombatConstants is not { } k || c.Fighter is not { } f || c.Stats is not { } stats || c.Medical is not { } med)
            return null;

        float str = CombatSystem.Eff(c, StatsEnumerated.Strength);
        float fists = DamageFormulas.UnarmedRating(stats[StatsEnumerated.MartialArts], f.UnarmedBonus, med.DustAttackPenalty, f.EncumbranceFactor,
            stats.Scale);
        float limbBonus = world is null ? 0 : CombatSystem.LimbUnarmedBonus(world, med);
        var packet = f.Unarmed
            ? DamageFormulas.UnarmedPacket(fists, stats.ScaledToughness, str, f.FistsItem, TargetKind.Human, null, f.DamageOutput, k, limbBonus)
            : DamageFormulas.Packet(CombatSystem.WeaponSkillLevel(c, f), CombatSystem.Eff(c, StatsEnumerated.Dexterity), str, f.Weapon!,
                TargetKind.Human, null, f.DamageOutput, k);
        return (packet.Cut, packet.Blunt, f.IsAnimal);
    }

    /// <summary>
    /// Takes <paramref name="damage"/> (the clamped f) x <see cref="ProgressPerDamage"/> material units off a door's
    /// <see cref="Fixture.DoorProgress"/> (a fraction of its <see cref="Fixture.DoorTarget"/>, as the repair adds); at 0 or below it breaks: unlocked
    /// and opened, the progress left where the blow took it (<c>FUN_14029d690</c> does not clamp it, so its panel reads the door damaged). True when
    /// it broke.
    /// </summary>
    static bool Damage(World world, Fixture door, float damage)
    {
        if (door.Kind != FixtureKind.Door || door.DoorBroken || world.Offline.Frozen(door.Owner)) return false;

        // the damage number at the door (FUN_14029d2b0); queued only while the host shows floaters
        world.Floaters?.Enqueue(Floater.BuildingHit(door.Position, (int)damage));
        door.DoorProgress -= damage * ProgressPerDamage / door.DoorTarget;
        if (door.DoorProgress > 0) return false;
        if (door.Lock is { } l) l.Locked = false;
        door.DoorBroken = true;
        FixtureRegistry.OpenDoor(door);
        return true;
    }

    /// <summary>
    /// A fight blow whose attack zone takes in a door (<see cref="CombatSystem"/>): <paramref name="damage"/> is clamp(2 blunt + 0.5 cut, 20, 60); a
    /// break tells navigation. The blow posts no character sound (the door's own <c>Break</c> is the host's door sounds).
    /// </summary>
    internal static void Strike(World world, Fixture door, float damage)
    {
        if (Damage(world, door, damage)) world.Fixtures.Touch(door);
    }

    /// <summary>
    /// Gives the free attackers whose way to their target is shut the gate (<see cref="FindGateBasher"/>) or the house door
    /// (<see cref="FindDoorBasher"/>) to bash, when the planner says so.
    /// </summary>
    void FindBashers(World world)
    {
        for (int s = 0; s < world.Characters.HighWater; s++) FindBasher(world, s);
    }

    /// <summary>
    /// The check of <see cref="FindBashers"/> for the one in <paramref name="s"/>. Whoever is given a gate or door leaves its chase
    /// (<see cref="PursuitSystem.DropChase"/>): a path to the target that failed before must not cost the target once the door is open. True when it
    /// was given one, or gave its target up.
    /// </summary>
    bool FindBasher(World world, int s)
    {
        var table = world.Characters;
        var next = table.Next;
        if (!next[s].Alive || next[s].Task != (byte)CharacterTask.Attack) return false;
        if (table.Cold(s) is not { IsPlayer: false, Bashing: null, IsImprisoned: false, Medical.Incapacitated: false, Carrying.IsNone: true,
                Fighter: not null } c)
            return false;

        var st = Combat!.StateOf(table.IdOf(s));
        int t = st.TargetSlot;
        if (t < 0 || t >= table.HighWater || !next[t].Alive || next[t].Generation != st.TargetGeneration) return false;

        if (FindGateBasher(world, s, t, c)) PursuitSystem.DropChase(ref next[s], c);
        else if (PlanFails(world, s, t, c, st)) return true;
        else if (FindDoorBasher(world, s, t, c)) PursuitSystem.DropChase(ref next[s], c);
        else if (PursuitSystem.PlansThroughDoors(c, st) && ShutInHouse(world, s, t))
            PursuitSystem.GiveUp(world, c, new CharacterId(t, next[t].Generation));
        else return false;

        return true;
    }

    /// <summary>
    /// Whether target <paramref name="t"/> is in a house shut to <paramref name="s"/> (<see cref="IsShutTo"/>), who is not in it: state 59
    /// DESTINATION_IS_ACCESSIBLE fails, so a melee fight starts only once a door is open (<see cref="PursuitSystem.BashesFirst"/>). A closed
    /// unlocked door is opened on a person's own way, and a gate has its own test (<see cref="BlockedForFight(World, int, int, CharacterCold)"/>).
    /// </summary>
    internal static bool ShutInHouse(World world, int s, int t) =>
        world.Sight.LocationBuildingOf(t) is { } building && building != world.Sight.LocationBuildingOf(s)
        && FirstDoor(world, building) is { IsGate: false } && world.Characters.Cold(s) is { } c && IsShutTo(world, c, building);

    /// <summary>
    /// Whether no door of the house <paramref name="building"/> lets <paramref name="c"/> through: all are locked, or all are closed and it opens none
    /// (<see cref="OpensNoDoor"/>).
    /// </summary>
    internal static bool IsShutTo(World world, CharacterCold c, string building) =>
        world.Fixtures.IsShut(building) || !world.Fixtures.HasOpenDoor(building) && OpensNoDoor(world, c);

    /// <summary>
    /// Whether <paramref name="c"/> is an animal by its repertoire, which has no row that opens a door (72 and 74, <b>Verified</b>, row table;
    /// docs/game/locks.md "Navigation"). A person who cannot open one just now, caged or kept in bed, is not meant.
    /// </summary>
    internal static bool OpensNoDoor(World world, CharacterCold c) => Repertoire.Of(world, c) == Repertoire.Animal;

    /// <summary>
    /// Gives the attacker in <paramref name="s"/> the main door (<see cref="MainGateDoor"/>) of the building its target <paramref name="t"/> is in
    /// to bash, when the building is another than its own, no door of it is open and the plan bashes it (<see cref="DoorPlan"/>). Row 4's 59 looks
    /// at the building the target is in and at no other (<c>FUN_140597030</c>, <b>Verified</b>): a target outdoors is shut in by no door, however
    /// near one or a closed gate it stands. Its own faction's locked door is unlocked there instead (<see cref="UnlocksOwn"/>). False when it gave
    /// none.
    /// </summary>
    bool FindDoorBasher(World world, int s, int t, CharacterCold c)
    {
        if (world.Sight.LocationBuildingOf(t) is not { } building || building == world.Sight.LocationBuildingOf(s)) return false;
        if (world.Fixtures.HasOpenDoor(building) || MainGateDoor(world, building) is not { } main) return false;
        if (world.Offline.StructureProtected(main.Door.Owner, c)) return false;

        bool unlocks = UnlocksOwn(main.Door, c, world.Characters.Cold(t)) && TaskStart.Eligible(world, c, TaskType.UnlockDoor);
        if (!unlocks && !_doorPlan.PlansBash(world, Combat, s, t, building, main.Door, main.Spot, this)) return false;

        c.Bashing = main.Door.Id;
        c.BashTime = 0;
        return true;
    }

    /// <summary>
    /// Whether the melee plan of the attacker in <paramref name="s"/> fails: the route to its target is locked and no bash or smash was planned
    /// (row 4's 90 has no provider), so the target is given up and the fight looks for another (<see cref="PursuitSystem.BashesFirst"/>; engine
    /// reading of the failed plan, as a walk that cannot get to its target reports it).
    /// </summary>
    bool PlanFails(World world, int s, int t, CharacterCold c, in CombatSlot st)
    {
        if (!PursuitSystem.PlansThroughLocks(c, st) || !BlockedForFight(world, s, t, c)) return false;

        PursuitSystem.GiveUp(world, c, new CharacterId(t, world.Characters.Next[t].Generation));
        return true;
    }

    /// <summary>
    /// The planner's view of an attacker whose target is shut in a building, reused across plans.
    /// </summary>
    readonly DoorPlan _doorPlan = new();

    /// <summary>
    /// Sends <paramref name="c"/>, a ransacker whose entry plan bashes the door <paramref name="doorId"/> (row 81), to bash it: it walks there and
    /// swings as an attacker would, and the door breaking ends it.
    /// </summary>
    internal void BashForErrand(CharacterCold c, string doorId)
    {
        c.Bashing = doorId;
        c.BashErrand = true;
        c.BashTime = 0;
    }

    /// <summary>
    /// How a walker gets through a locked door (docs/game/locks.md "Locked doors on the way").
    /// </summary>
    internal enum DoorWayKind : byte
    {
        /// <summary>
        /// No way: the walk's plan fails.
        /// </summary>
        None,
        /// <summary>
        /// 80 / 78 Unlocking door (here): its own door, unlocked and opened.
        /// </summary>
        Unlock,
        /// <summary>
        /// 287 / 81 Bashing door: broken open.
        /// </summary>
        Bash,
        /// <summary>
        /// 76 Lockpicking: picked, then opened (on the way in).
        /// </summary>
        Pick,
        /// <summary>
        /// 285 Cutting lock: the lock cut through with a tool, then the door opened (on the way in).
        /// </summary>
        Cut,
        /// <summary>
        /// Another faction's door that lets it through (<see cref="Player.PlayerRoster.MayPassDoor"/>): opened, shut and locked again behind it.
        /// </summary>
        Pass,
    }

    /// <summary>
    /// Whether the way <paramref name="kind"/> needs no break-in: the walker's own door, or one that lets it through.
    /// </summary>
    internal static bool Admits(DoorWayKind kind) => kind is DoorWayKind.Unlock or DoorWayKind.Pass;

    /// <summary>
    /// <see cref="CharacterCold.BashTime"/> of a walker sent through its door that has not walked to it yet.
    /// </summary>
    const float DoorWayFresh = -3;

    /// <summary>
    /// The row that takes the walker in <paramref name="s"/> through the building's locked doors (docs/game/locks.md "Locked doors on the way"):
    /// out of the building it stands in (<see cref="WayOut"/>), else into it (<see cref="WayIn"/>, through <paramref name="door"/>, else its main
    /// door). <paramref name="order"/>: the walk is a player's order being planned (<see cref="Restricted"/>). None for a member of an AI-run
    /// squad living in an outpost on a walk of the AI's, through a building of the player's (<see cref="SquadAutonomy.KeepsPlayerLocks"/>).
    /// One the door lets through (<see cref="Player.PlayerRoster.MayPassDoor"/>) works no lock (engine choice).
    /// </summary>
    internal DoorWayKind WayThrough(World world, int s, string building, Fixture? door = null, bool order = false)
    {
        var c = world.Characters.Cold(s)!;
        var at = world.Characters.Next[s].Position;

        // A walk needs 84 or 85 before it can plan work on the lock. Both have the same repertoire as 72.
        if (!TaskStart.Eligible(world, c, TaskType.OpenDoor)) return DoorWayKind.None;
        if (!order && SquadAutonomy.KeepsPlayerLocks(c) && world.Fixtures.OwnedByHuman(world, building))
            return DoorWayKind.None;

        door ??= MainDoor(world, building);
        if (door is not null && world.Players.MayPassDoor(world, door, c.Faction)) return DoorWayKind.Pass;

        if (world.Sight.BuildingOf(s) == building) return WayOut(world, c, building, at);

        return WayIn(world, c, building, at, door, order);
    }

    /// <summary>
    /// The way out (state 60's !55, <b>Verified</b>, row table): 80 Unlocking door here when the door is its own (<see cref="IsMine"/>); else 287
    /// Bashing door (<see cref="Bashes"/>); else none (lockpicking and cutting give !54, which only the way in asks for). 80's desire is 0 for the
    /// player's faction (<c>FUN_140599100</c>, <b>Verified</b>; <see cref="RowDesires"/>), so a house the player has locked keeps the player's people
    /// inside it ("I can't get out of here.") until its door is unlocked; the way in through the same door is theirs (78, 1.0). A gate has
    /// no inside: 78 serves it from either side. A house frozen for its owner's absence lets anyone inside unlock it (engine choice): its door can
    /// be neither bashed nor picked.
    /// </summary>
    DoorWayKind WayOut(World world, CharacterCold c, string building, Vector3 at)
    {
        if (world.Offline.Frozen(world.Fixtures.DoorOwner(building))) return DoorWayKind.Unlock;
        if (IsMine(world, c, building))
            return world.Players.Includes(c) && MainDoor(world, building) is not { IsGate: true } ? DoorWayKind.None : DoorWayKind.Unlock;

        return Bashes(world, c, building, at) ? DoorWayKind.Bash : DoorWayKind.None;
    }

    /// <summary>
    /// The way in (state 59's 52 and !54, <b>Verified</b>, row table and the planner's best-first order): 78 / 140 Unlocking door when the door is
    /// its own (list B <c>isObjectMine</c>, which 81's list B excludes); else 81 Bashing door when it may (<see cref="Bashes"/>; desire 1 or 1.1);
    /// else, where the restricted rows are offered (<see cref="Restricted"/>), 285 Cutting lock (desire 1.0) with a tool (122 <c>hasTools</c>) and
    /// a working arm, else 76 Lockpicking (desire 0.1) when its skill condition holds (166, <see cref="Lockpicking.Allowed"/>); else none. None
    /// either into a building of a human faction mutual war keeps the walker's from (<see cref="Factions.ClanShield"/>, <b>Engine</b>).
    /// </summary>
    DoorWayKind WayIn(World world, CharacterCold c, string building, Vector3 at, Fixture? door, bool order)
    {
        if (IsMine(world, c, building)) return DoorWayKind.Unlock;
        if (!c.IsPlayer && world.Offline.BreakInBlocked(world.Fixtures.OwnerOf(building))) return DoorWayKind.None;
        if (Factions.ClanShield.ShieldsProperty(world, c, world.Fixtures.OwnerOf(building), at)) return DoorWayKind.None;
        if (Bashes(world, c, building, at)) return DoorWayKind.Bash;
        if (!Restricted(c, order) || door is not { IsGate: false, Lock: { } l }) return DoorWayKind.None;

        if (Lockpicking.BestTool(c) is not null && Lockpicking.CanWork(c)) return DoorWayKind.Cut;
        return Picking.Allowed(c, l.Level) ? DoorWayKind.Pick : DoorWayKind.None;
    }

    /// <summary>
    /// The restricted rows (76, 140, 185, 285, 202, 122, 270) are offered to the plan (<c>FUN_14051bae0</c>, <b>Verified</b>): always to a character
    /// whose faction is not the player's, to the player's characters only in the search of an order (the order being planned, or the walk an
    /// order runs).
    /// </summary>
    static bool Restricted(CharacterCold c, bool order) => !c.IsPlayer || order || c.Running is { Source: TaskSource.Order };

    /// <summary>
    /// 81 / 287 Bashing door may serve (<b>Verified</b>, row table): the door is not its own (70) and its faction is no ally of the walker's (128),
    /// it has a weapon (an animal its natural one) and its bash desire is above 0 (<see cref="DoorPlan.AggressiveTowards"/>); never at a gate,
    /// which its own rows bash (123 / 290, <see cref="GatePlan"/>).
    /// </summary>
    bool Bashes(World world, CharacterCold c, string building, Vector3 at)
    {
        if (c.Fighter is not { } f || !f.IsAnimal && f.Unarmed || IsMine(world, c, building)) return false;
        if (AlliedTo(c, world.Fixtures.DoorOwner(building)) || MainDoor(world, building) is { IsGate: true }) return false;

        return DoorPlan.AggressiveTowards(world, Combat, c, building, at) > 0;
    }

    /// <summary>
    /// State 128 <c>isAlly</c> towards a door's faction: a relation at or above the ally threshold.
    /// </summary>
    bool AlliedTo(CharacterCold c, int owner) =>
        Combat?.Relations is { } r && r.Contains(c.Faction) && r.Contains(owner) && r.Get(c.Faction, owner) >= FactionRelations.AllyThreshold;

    /// <summary>
    /// State 60 LOCATION_IS_ACCESSIBLE with its providers (<c>FUN_1405a2710</c>, <b>Verified</b>): a walk to <paramref name="to"/> can be planned
    /// unless the character stands in a building shut to it (<see cref="IsShutTo"/>; a person opens a closed unlocked door on the way, 74) that does
    /// not cover the point, and has no way out through its doors (<see cref="WayOut"/>).
    /// </summary>
    public bool CanLeave(World world, int s, Vector2 to)
    {
        var c = world.Characters.Cold(s)!;
        if (world.Sight.BuildingOf(s) is not { } building || !IsShutTo(world, c, building) || world.Sight.Covers(building, to.X, to.Y))
            return true;

        return c.IsImprisoned || world.Players.EntersLocked(world, building, c.Faction)
            || WayThrough(world, s, building) != DoorWayKind.None;
    }

    /// <summary>
    /// State 59 DESTINATION_IS_ACCESSIBLE with its providers (<c>FUN_140597030</c>, <b>Verified</b>): a walk to <paramref name="to"/> can be planned
    /// unless the point lies in another building shut to it (<see cref="IsShutTo"/>) and the walker has no way in through
    /// its doors (<see cref="WayIn"/>). Asked for a player's move order, so the restricted rows are offered.
    /// </summary>
    public bool CanEnter(World world, int s, Vector3 to)
    {
        int place = world.Sight.PlaceAtPoint(to);
        if (place < 0) return true;

        string building = world.Sight.PlaceKey(place);
        var c = world.Characters.Cold(s)!;
        if (building == world.Sight.BuildingOf(s) || !IsShutTo(world, c, building)) return true;
        if (world.Players.EntersLocked(world, building, c.Faction)) return true;
        return WayThrough(world, s, building, order: true) != DoorWayKind.None;
    }

    /// <summary>
    /// Sends a walker through <paramref name="door"/> (<see cref="DoorWayStep"/>): it walks to the door on its own side, unlocks or bashes it, then
    /// goes on with its walk to <paramref name="goal"/>; the walk's task and goal stay on all along, and only its paths go to the door first
    /// (<see cref="CharacterCold.DoorSpot"/>). The way is a step of the plan the walk belongs to, as the
    /// original's planner puts the door rows in front of the walk (docs/game/locks.md "Locked doors on the way"), held by it alone
    /// (<see cref="DoorWayHolder"/>): an NPC with a kept plan takes it as its plan's step (<see cref="AiSystem.TakeDoorStep"/>), which its AI ends and
    /// may replace as any running step; one an engine goal holds as a step of its act-out (<see cref="AiMind.Duty"/>); anyone else (a player's
    /// character, an NPC on an order, on a goal that is its own plan, or of no mind) as a step of the task that runs its walk, until
    /// another task starts.
    /// </summary>
    internal static void StartDoorWay(World world, int s, Fixture door, Vector2 goal, byte mode)
    {
        var c = world.Characters.Cold(s)!;
        (c.Bashing, c.BashErrand, c.BashTime, c.DoorWay) = (door.Id, true, DoorWayFresh, (goal, mode));
        c.DoorSpot = null;
        c.DoorWayHold = (HolderOf(world, s, c, door), c.Running);

        ref var n = ref world.Characters.Next[s];
        n.Flags |= (ushort)MoveFlags.DoorWay;
        HoldWalk(ref n, c);
    }

    /// <summary>
    /// The walk waits for the door: its path or request is dropped, and it has not failed.
    /// </summary>
    static void HoldWalk(ref CharacterHot n, CharacterCold c)
    {
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
        n.PathCursor = 0;
        c.PathRequest = 0;
        c.PathFailed = false;
    }

    /// <summary>
    /// Whether the walk of a character on its way through a door still leads through it: the same walk (its task may ask for its path again), or one
    /// to another goal through that house's door (out of it from inside, into it from outside), which the way serves from now on. False, and nothing
    /// changed, for a walk the door is not on, or one of another task.
    /// </summary>
    bool KeepsWay(World world, int s, CharacterCold c)
    {
        ref readonly var n = ref world.Characters.Next[s];
        if (c.DoorWay is not { } way || !WayHeld(c)) return false;
        if (n.Goal == way.Goal) return true;
        if (world.Fixtures.Find(c.Bashing!) is not { } door) return false;

        bool near = Vector2.DistanceSquared(n.Goal, way.Goal) <= PursuitSystem.RepathDistance * PursuitSystem.RepathDistance;
        bool inside = world.Sight.BuildingOf(s) == door.Building;
        if (!near && (door.IsGate || inside == world.Sight.Covers(door.Building, n.Goal.X, n.Goal.Y))) return false;

        c.DoorWay = (n.Goal, n.Mode);
        return true;
    }

    /// <summary>
    /// The plan a new way through <paramref name="door"/> is a step of (<see cref="StartDoorWay"/>): an NPC's kept plan when it takes the step
    /// (<see cref="AiSystem.TakeDoorStep"/>, never for the player's faction, whose sources decide), else the engine goal holding it, else its walk.
    /// </summary>
    static DoorWayHolder HolderOf(World world, int s, CharacterCold c, Fixture door)
    {
        var leaf = world.Fixtures.DoorSpotOf(door)?.Centre ?? door.Position;
        if (!DecisionSystem.Decides(c) && AiSystem.TakeDoorStep(c, DoorStepRow(world, s, door), leaf)) return DoorWayHolder.Plan;

        return c.Ai?.Duty is not null ? DoorWayHolder.Goal : DoorWayHolder.Walk;
    }

    /// <summary>
    /// Whether the plan the walker's way through its door is a step of still runs (<see cref="CharacterCold.DoorWayHold"/>): its kept plan's door
    /// step (or the engine goal whose plan it is, while it holds the character), the engine goal, or the walk's task under the provenance the way
    /// began on.
    /// </summary>
    static bool WayHeld(CharacterCold c) => c.DoorWayHold.By switch
    {
        DoorWayHolder.Plan => AiSystem.RunsDoorStep(c) || c.Ai?.Duty is not null,
        DoorWayHolder.Goal => c.Ai?.Duty is not null,
        _ => SameWalk(c.Running, c.DoorWayHold.Walk),
    };

    /// <summary>
    /// Whether provenance <paramref name="now"/> is still the walk <paramref name="began"/> (both none, or the same source, row, task and start tick: a
    /// job index renumbered by a list edit is the same walk, a task started anew is not).
    /// </summary>
    internal static bool SameWalk(RunningTask? now, RunningTask? began) =>
        now is null ? began is null
        : began is not null && now.Source == began.Source && now.Row == began.Row && now.Task == began.Task && now.Tick == began.Tick;

    /// <summary>
    /// The row of the way through <paramref name="door"/> its walker takes (<see cref="WayThrough"/>; docs/game/locks.md "Locked doors on the way"):
    /// out of the building it stands in 80 Unlocking door here or 287 Bashing door; in, 78 Unlocking door, 81 Bashing door, 76 Lockpicking or
    /// 285 Cutting lock.
    /// </summary>
    static TaskType DoorStepRow(World world, int s, Fixture door)
    {
        bool inside = world.Sight.BuildingOf(s) == door.Building;
        return world.SystemOf<LockSystem>()?.WayThrough(world, s, door.Building, door) switch
        {
            DoorWayKind.Unlock => inside ? TaskType.UnlockDoorHere : TaskType.UnlockDoor,
            DoorWayKind.Bash => inside ? TaskType.BashDoorHere : TaskType.BashDoor,
            DoorWayKind.Pick => TaskType.PickLock,
            DoorWayKind.Cut => TaskType.CutLock,
            DoorWayKind.Pass => TaskType.OpenDoor,
            _ => TaskType.None,
        };
    }

    /// <summary>
    /// One tick of a walker's way through its door (<see cref="ReachDoor"/>): a basher draws first (<see cref="DrawForBash"/>); at the door, one no
    /// longer locked is opened (74 / 72); else the way works it (<see cref="WorkOnTheWay"/>); once the door is open, broken or gone the walk goes on.
    /// It runs only while the plan it is a step of does (<see cref="WayHeld"/>): a step ended or replaced, the goal gone or another task started
    /// drops the way, the movement left as that left it.
    /// </summary>
    void DoorWayStep(World world, Span<CharacterHot> next, int s, CharacterCold c, Fixture? door)
    {
        var table = world.Characters;
        if (!WayHeld(c))
        {
            DropDoorWay(ref next[s], c);
            if (next[s].Task == (byte)CharacterTask.GoTo && (next[s].Flags & (ushort)MoveFlags.AnyPath) == 0)
                TaskStart.Stand(table, s);
            return;
        }

        if (door is null || door.OpenForEntry || world.Fixtures.DoorSpotOf(door) is not { } spot)
        {
            WalkOn(table, s, c);
            return;
        }
        if (c.Medical is { Incapacitated: true })
        {
            DropDoorWay(ref next[s], c);
            return;
        }

        bool locked = door.Lock is { EffectivelyLocked: true };
        var way = locked ? WayThrough(world, s, door.Building, door) : DoorWayKind.None;
        if (way == DoorWayKind.Bash && DrawForBash(c)) return;
        if (!ReachDoor(world, next, s, c, door, spot)) return;

        if (!locked)
        {
            if (world.Offline.Frozen(door.Owner)) world.Fixtures.LetPass(door);
            OpenBy(world, door, c.Faction);
            WalkOn(table, s, c);
        }
        else WorkOnTheWay(world, s, c, door, spot, way);
    }

    /// <summary>
    /// Works the walker's locked door by its <paramref name="way"/> (<see cref="WayThrough"/>): its own lock for <see cref="LockWorkSeconds"/>
    /// (80 / 78), anyone else's bashed as an attacker bashes (287 / 81), picked (76) or cut (285); with no way left the way fails.
    /// </summary>
    void WorkOnTheWay(World world, int s, CharacterCold c, Fixture door, DoorSpot spot, DoorWayKind way)
    {
        switch (way)
        {
            case DoorWayKind.Unlock:
                UnlockOnTheWay(world, s, c, door);
                break;
            case DoorWayKind.Bash:
                BashOnTheWay(world, s, c, door, spot);
                break;
            case DoorWayKind.Pick:
                PickOnTheWay(world, s, c, door);
                break;
            case DoorWayKind.Cut:
                CutOnTheWay(world, s, c, door);
                break;
            case DoorWayKind.Pass:
                LetThrough(world, door, s);
                OpenBy(world, door, c.Faction);
                WalkOn(world.Characters, s, c);
                break;
            default:
                FailDoorWay(world, s, c);
                break;
        }
    }

    /// <summary>
    /// Row 6 Equipping weapon before a bash (docs/game/locks.md "Bash door"): list B of 81, 226 and 287 holds 5, a melee weapon in hand, ahead of
    /// the walk to the door (57), and row 6 draws it at once, which takes that update (Task_EquipBestWeapon). True when it drew. A fighter's
    /// weapon is its fight's, left alone; a character without a melee weapon (an animal, its natural one) draws nothing.
    /// </summary>
    static bool DrawForBash(CharacterCold c)
    {
        if (c.InCombat || c.Fighter is not { } f) return false;

        var melee = CombatSystem.MeleeDrawn(f);
        if (melee == WeaponKinds.None || c.DrawnWeapon == melee) return false;

        c.DrawnWeapon = melee;
        return true;
    }

    /// <summary>
    /// The door's lock picked on the way (Task_PickLock, <see cref="Lockpicking.Step"/>, with the pick's clip and floaters; a weapon in hand is put
    /// away first, an update with no clip): picked, the door is opened and the walk goes on.
    /// </summary>
    void PickOnTheWay(World world, int s, CharacterCold c, Fixture door)
    {
        if (c.StaggeredUntil > world.Tick) return;   // a stagger interrupts the picking

        var work = PickWorkOf(world, c);
        var outcome = Picking.Step(world, s, door, world.TickSeconds, Crimes);
        if (outcome == PickOutcome.Sheathing) return;

        c.PickWork = work;
        if (outcome is PickOutcome.Success or PickOutcome.Failed) PickFloater(world, s, outcome == PickOutcome.Success);
        if (outcome is not (PickOutcome.Success or PickOutcome.Open)) return;

        world.EmitSound(SoundKind.Unlocked, s, world.Characters.Next[s].Position);
        OpenBy(world, door, c.Faction);
        WalkOn(world.Characters, s, c);
    }

    /// <summary>
    /// The door's lock cut on the way (Task_CutLock, <see cref="Lockpicking.CutLock"/>, a weapon in hand put away first): cut through, the door is
    /// opened and the walk goes on.
    /// </summary>
    void CutOnTheWay(World world, int s, CharacterCold c, Fixture door)
    {
        StampCutWork(world, c);
        if (!Picking.CutLock(world, s, door, world.TickSeconds, Crimes)) return;

        world.EmitSound(SoundKind.Unlocked, s, world.Characters.Next[s].Position);
        OpenBy(world, door, c.Faction);
        WalkOn(world.Characters, s, c);
    }

    /// <summary>
    /// Brings the walker to its door, the stand spot <see cref="BashStandOff"/> out on its own side (outside a house for one not in it, wherever it
    /// comes from): true once it stands there (stopped, facing the leaf; a gate has a longer reach). A walk there that ends elsewhere fails the
    /// way; one that no longer leads through the door (<see cref="KeepsWay"/>) drops it.
    /// </summary>
    bool ReachDoor(World world, Span<CharacterHot> next, int s, CharacterCold c, Fixture door, DoorSpot spot)
    {
        var table = world.Characters;
        ref var n = ref next[s];
        bool walking = (n.Flags & (ushort)MoveFlags.AnyPath) != 0;
        if (walking && !KeepsWay(world, s, c))
        {
            DropDoorWay(ref n, c);
            return false;
        }

        if (!AtLeaf(door, n, spot))
        {
            if (c.DoorSpot is null) SendToDoor(world, s, c, door, spot);
            else if (!walking) FailDoorWay(world, s, c);
            return false;
        }

        if (walking) HoldWalk(ref n, c);
        c.DoorSpot = null;
        if (c.BashTime < 0) c.BashTime = 0;

        var face = new Vector2(spot.Centre.X, spot.Centre.Z) - Flat(n.Position);
        if (face.LengthSquared() > 1e-4f) n.Yaw = StrictMathF.Atan2(face.X, face.Y);
        return true;
    }

    /// <summary>
    /// Asks the walker's path to the stand spot at the door on its way, <see cref="BashStandOff"/> out on its own side, at the height of the leaf's
    /// foot (<see cref="CharacterCold.DoorSpot"/>).
    /// </summary>
    void SendToDoor(World world, int s, CharacterCold c, Fixture door, DoorSpot spot)
    {
        ref var n = ref world.Characters.Next[s];
        bool outside = !door.IsGate && world.Sight.LocationBuildingOf(s) != door.Building;
        var stand = outside ? StandSpot(door, spot) : GateStandSpot(Regions, door.Building, spot, n.Position);
        c.DoorSpot = new Vector3(stand.X, spot.Foot, stand.Y);
        c.BashTime = -1;
        n.Flags |= (ushort)MoveFlags.NeedPath;
    }

    /// <summary>
    /// Its own door's lock worked on the way (Task_UnlockDoor, 0.3 per game second): cleared with the unlock sound, the door opened
    /// (<see cref="UnlockAndOpen"/>), and the walk goes on. A frozen house's door shuts and locks again behind the walker.
    /// </summary>
    void UnlockOnTheWay(World world, int s, CharacterCold c, Fixture door)
    {
        c.BashTime += world.TickSeconds;
        StampLockWork(world, c, c.BashTime, locking: false);
        if (c.BashTime < LockWorkSeconds) return;

        UnlockAndOpen(world, s, c, door);
        if (world.Offline.Frozen(door.Owner))
        {
            door.ShutBehind = ShutBehind.Lock;
            if (world.Fixtures.DoorSpotOf(door) is { } spot) _closeBehind.NotePassing(world, door, spot, s);
        }

        WalkOn(world.Characters, s, c);
    }

    /// <summary>
    /// Another's door bashed on the way (Task_BashDoor, shared with the attackers' 81): a body in the way fails it (the task is impossible); each
    /// update books Burglary against the door's owner, a blow lands once a clip cycle, and the breaking one sends the walker on.
    /// </summary>
    void BashOnTheWay(World world, int s, CharacterCold c, Fixture door, DoorSpot spot)
    {
        var table = world.Characters;
        var face = new Vector2(spot.Centre.X, spot.Centre.Z) - Flat(table.Next[s].Position);
        if (InTheWay(world, s, face))
        {
            FailDoorWay(world, s, c);
            return;
        }

        if (Crimes is not null && door.Owner >= 0 && door.Owner != c.Faction)
            Crimes.SetPending(world, s, Crime.CrimeCode.Burglary, door.Owner, CharacterId.None, Crime.CrimeSystem.MinTimer);
        if (!BashBlowLands(c, world.Tick, world.TickSeconds) || !Hit(world, door, c)) return;

        world.Fixtures.Touch(door);
        WalkOn(table, s, c);
    }

    /// <summary>
    /// The door is open: the walker's way ends and its walk to its goal goes on (a fight's pursuit asks for its own path).
    /// </summary>
    static void WalkOn(CharacterTable table, int s, CharacterCold c)
    {
        bool walks = c.DoorWay is not null;
        StopBashing(table, s, c);
        ref var n = ref table.Next[s];
        if (walks && n.Task is not ((byte)CharacterTask.Attack or (byte)CharacterTask.Idle)) n.Flags |= (ushort)MoveFlags.NeedPath;
    }

    /// <summary>
    /// The way through the door fails: a move ends as one with no path found does (<see cref="MovementSystem.FailWalk"/>); any other task (a job, a
    /// bed, a fight's chase) keeps on with its walk failed (<see cref="MovementSystem.FailPath"/>), which its owner reads as for one that found no way.
    /// </summary>
    static void FailDoorWay(World world, int s, CharacterCold c)
    {
        var table = world.Characters;
        StopBashing(table, s, c);
        ref var n = ref table.Next[s];
        if (n.Task == (byte)CharacterTask.GoTo)
        {
            MovementSystem.FailWalk(world, s);
        }
        else if (n.Task != (byte)CharacterTask.Idle)
        {
            MovementSystem.FailPath(ref n, c);
        }
        else
        {
            TaskStart.Stand(table, s);
            c.WalkEnd = WalkEnd.Failed;
        }
    }

    /// <summary>
    /// An order takes the NPC: a bash errand on its way stops (<see cref="StopBashing"/>), else its way through a door is dropped
    /// (<see cref="DropDoorWay"/>); a bash the player ordered is left to its order.
    /// </summary>
    static void ReleaseDoorWay(CharacterTable table, int s, CharacterCold c)
    {
        if (c.BashErrand && !c.BashOrdered) StopBashing(table, s, c);
        else
            DropDoorWay(ref table.Next[s], c);
    }

    /// <summary>
    /// Ends a walker's way through its door, leaving its walk as it is: one still on the leg to the door asks for its way to its goal.
    /// </summary>
    static void DropDoorWay(ref CharacterHot n, CharacterCold c)
    {
        if (c.DoorWay is null) return;

        if (c.DoorSpot is not null && (n.Flags & (ushort)MoveFlags.AnyPath) != 0) n.Flags |= (ushort)MoveFlags.NeedPath;
        (c.DoorWay, c.DoorSpot, c.Bashing, c.BashErrand, c.BashTime) = (null, null, null, false, 0);
        c.DoorWayHold = default;
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.DoorWay);
    }

    /// <summary>
    /// The spot <see cref="BashStandOff"/> out from the leaf, on the side away from the building's origin.
    /// </summary>
    static Vector2 StandSpot(Fixture door, DoorSpot spot)
    {
        var n = new Vector2(spot.Normal.X, spot.Normal.Z);
        if (n.LengthSquared() < 1e-6f) n = Vector2.UnitY;
        n = Vector2.Normalize(n);
        var centre = new Vector2(spot.Centre.X, spot.Centre.Z);
        if (Vector2.Dot(centre - Flat(door.Position), n) < 0) n = -n;
        return centre + n * BashStandOff;
    }

    /// <summary>
    /// The state of one scan for a body in the basher's way.
    /// </summary>
    struct WayScan
    {
        /// <summary>
        /// The character table scanned.
        /// </summary>
        public CharacterTable Table;
        /// <summary>
        /// The basher's slot.
        /// </summary>
        public int Self;
        /// <summary>
        /// The basher's place and the unit way it faces.
        /// </summary>
        public Vector2 At, Face;
        /// <summary>
        /// The basher's radius, and the distance to the leaf (the line stops there).
        /// </summary>
        public float Radius, Leaf;
        /// <summary>
        /// Whether a body is in the way.
        /// </summary>
        public bool Found;
    }

    /// <summary>
    /// A character ahead of the basher within <see cref="BashBlockGap"/> whose body the line along its facing meets (<c>FUN_14033d690</c>,
    /// <b>Observed</b>: a ray from 12 up along the facing at each sensed character in front with that gap; any character, ally or not). Engine
    /// reading: the ray is the flat line against the body's radius, stopped by the door leaf; a body lying down (the ray starts 12 up) does not
    /// count.
    /// </summary>
    static bool InTheWay(World world, int s, Vector2 face)
    {
        float leaf = face.Length();
        if (leaf < 1e-3f) return false;
        var table = world.Characters;
        var scan = new WayScan { Table = table, Self = s, At = Flat(table.Previous[s].Position), Face = face / leaf, Leaf = leaf,
                Radius = CombatSteering.Radius(table.Cold(s)) };
        world.Grid.Query(scan.At.X, scan.At.Y, scan.Radius + BashBlockGap + CombatTuning.DefaultFootprint * 4, ref scan, static (int o, ref WayScan w)
                =>
        {
            if (w.Found || o == w.Self || !w.Table.Previous[o].Alive || w.Table.Cold(o) is { Medical.Incapacitated: true })
                return;

            var to = Flat(w.Table.Previous[o].Position) - w.At;
            float rc = CombatSteering.Radius(w.Table.Cold(o));
            float along = Vector2.Dot(to, w.Face);
            if (along <= 0 || along >= w.Leaf || to.Length() - w.Radius - rc >= BashBlockGap) return;
            if (MathF.Abs(w.Face.X * to.Y - w.Face.Y * to.X) < rc) w.Found = true;
        });
        return scan.Found;
    }

    /// <summary>
    /// Ends a character's bash: its bash state cleared and its walk to the door dropped. A fight's basher that is on another task by now, or an
    /// ordered one on another walk's task, keeps the walk that task asked for: dropped, it stood there on that task for good.
    /// </summary>
    static void StopBashing(CharacterTable table, int s, CharacterCold c)
    {
        bool taken = c.DoorWay is null && !c.BashErrand
            && table.Next[s].Task != (byte)(c.BashOrdered ? CharacterTask.GoTo : CharacterTask.Attack);
        DropDoorWay(ref table.Next[s], c);
        c.Bashing = null;
        c.BashWall = false;
        c.BashErrand = false;
        c.BashOrdered = false;
        c.BashTime = 0;
        if (taken) return;

        ref var n = ref table.Next[s];
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
        n.PathCursor = 0;
        c.PathRequest = 0;
        n.TaskTime = 0;   // the pursuit asks for a path to the target at once
    }
}