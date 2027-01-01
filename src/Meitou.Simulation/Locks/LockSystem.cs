using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Pick the lock of <see cref="Prisoner"/>'s cage (the original's Task_PickLock with a character target): the characters (the selection when empty)
/// walk to it, or a caged one picks it where it stands: its own, or another in its reach (<see cref="LockSystem"/>'s <c>PrisonerReaches</c>).
/// </summary>
public sealed record PickLockOrder(IReadOnlyList<CharacterId> Characters, CharacterId Prisoner) : OrderCommand
{
    /// <summary>
    /// The cage to pick instead, by fixture id, when it is empty (then <see cref="Prisoner"/> is None).
    /// </summary>
    public string? Cage { get; init; }
}

/// <summary>
/// The player's Escape: the characters (the selection when empty) get order 207 Escape cage (<see cref="CageEscape"/>, Task_GetOutOfCage), held while
/// the cage is locked; whether it is an escape is the task's flag (<see cref="Locks.FixtureRegistry.GetOut"/>).
/// </summary>
public sealed record GetOutOrder(IReadOnlyList<CharacterId> Characters) : OrderCommand;

/// <summary>
/// A quick right click on <see cref="Occupant"/>, one of the player's characters in another faction's cage, that gives the occupant no order of its
/// own (<c>FUN_1407fc6e0</c>, <b>Verified</b>): with <see cref="Alt"/> the characters (the selection when empty) get 76 Pick Lock on a locked cage
/// (<see cref="PickLockOrder"/>) or 207 Escape on an unlocked one (<see cref="GetOutOrder"/>), the queue cleared; without it only the hint.
/// </summary>
public sealed record CageClickOrder(IReadOnlyList<CharacterId> Characters, CharacterId Occupant, bool Alt) : OrderCommand;

/// <summary>
/// The player's lock orders (docs/simulation.md "Arrest and jail"): picking a cage's lock (<see cref="Lockpicking.Step"/> once a tick while in reach,
/// with its pending crime, rolls and XP) and getting out of a cage (<see cref="FixtureRegistry.GetOut"/>). Serial phases only; the picker's fixture
/// is <see cref="CharacterCold.PickingLock"/>. The NPCs' rounds (releasing served prisoners, locking up at night, keeping cages locked) are in
/// LockSystem.Rounds.cs.
/// </summary>
public sealed partial class LockSystem(GameConstants constants, BodyOptions options) : ITickSystem
{
    /// <summary>
    /// A picker outside the cage works on it within the cage's <c>use range</c> plus this.
    /// </summary>
    public const float Reach = 15;

    /// <summary>
    /// The lock-picking rolls and XP.
    /// </summary>
    public Lockpicking Picking { get; } = new(constants, options);
    /// <summary>
    /// The crime system that hears of break-ins (null: none).
    /// </summary>
    public Crime.CrimeSystem? Crimes { get; set; }


    /// <summary>
    /// The lock orders: buying a house, picking and forcing locks, cages, shackles, doors and the gate regions.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            switch (command)
            {
                case BuyBuilding buy:
                    world.Fixtures.Buy(world, buy);
                    break;
                case PickLockOrder pick:
                    PickLockInput(world, pick);
                    break;
                case GetOutOrder getOut:
                    GetOutInput(world, getOut);
                    break;
                case CageClickOrder click:
                    CageClickInput(world, click);
                    break;
                case ShackleOrder shackles:
                    ShackleInput(world, shackles);
                    break;
                case PutShacklesOrder putOn:
                    PutShacklesInput(world, putOn);
                    break;
                case TakeOffShacklesOrder takeOff:
                    TakeOffShacklesInput(world, takeOff);
                    break;
                case ToggleDoorsOrder or ToggleDoorLocksOrder or Construction.SetBuildingPublic or Construction.SetSiteAccessTier:
                    DoorInputs(world, command);
                    break;
                case DoorOrder door:
                    DoorOrderInput(world, door);
                    break;
                case DoorLockOrder doorLock:
                    DoorLockInput(world, doorLock);
                    break;
                case SetFreeOrder free:
                    SetFreeInput(world, free);
                    break;
                case GetInCageOrder getIn:
                    GetInInput(world, getIn);
                    break;
                case ForceLockOrder force:
                    ForceInput(world, force);
                    break;
                case GateRegionsCommand regions:
                    GateInputs(world, regions);
                    break;
            }
        }
    }

    /// <summary>
    /// A pick-lock order: every character listed that can reach the cage (for a prisoner, its own or one in its reach) picks its lock, each adding
    /// its time to the lock's (the original's order dispatch <c>FUN_1407fa650</c> gives 76 to the whole selection, docs/game/locks.md "Player orders
    /// on locks").
    /// </summary>
    void PickLockInput(World world, PickLockOrder pick)
    {
        var table = world.Characters;
        Fixture? cage;
        if (pick.Cage is not null)
        {
            cage = world.Fixtures.Find(pick.Cage) is { Kind: FixtureKind.Cage } empty ? empty : null;
        }
        else
        {
            cage = table.TryResolveNext(pick.Prisoner, out int p) && table.Cold(p) is { IsImprisoned: true, InWhat: { } where }
                ? world.Fixtures.Find(where)
                : null;
        }

        if (cage is null) return;
        foreach (var id in world.Ordered(pick, pick.Characters))
        {
            if (!table.TryResolveNext(id, out int s) || table.Cold(s) is not { Medical.Incapacitated: false } c
                    || !c.CarriedBy.IsNone)
                continue;

            if (c.IsImprisoned && !PrisonerReaches(world, c, cage, table.Next[s].Position)) continue;

            // A prisoner picks where it stands.
            StartWork(world, s, c.IsImprisoned ? CharacterTask.Idle : CharacterTask.GoTo, TaskType.PickLock, cage.Id,
                queued: pick.Queued, point: OrderEntry.AtBuilding(world, pick, cage.Position));
        }
    }

    /// <summary>
    /// Whether a prisoner held at <paramref name="at"/> reaches <paramref name="cage"/> to work its lock (pick, cut or break): its own always,
    /// another while it is <c>isAtLocation</c> for a character that is not moving (<c>AI::isWithinChoppingRange</c>, <c>FUN_14059c6d0</c>,
    /// <b>Verified</b>): the flat distance to the cage's position marker nearest it below twice the cage's <c>use range</c>, on the cage's floor.
    /// No walk can bring it there: the walks that give <c>isAtLocation</c> (1, 29, 67) are not in the imprisoned or chained repertoire (#1594).
    /// Task_CutLock and Task_BruteForceLock resolve a character target to the cage it is held in (<c>FUN_140352af0</c>, <c>FUN_140353350</c>,
    /// <b>Observed</b>) and rows 285 / 286 have no imprisoned test, as the pick, so the same reach holds for them (#1618); for a pole's prisoner
    /// too (the rows are registered for the chained repertoire).
    /// </summary>
    static bool PrisonerReaches(World world, CharacterCold prisoner, Fixture cage, Vector3 at)
    {
        if (prisoner.InWhat == cage.Id) return true;
        if (cage.Kind != FixtureKind.Cage) return false;

        var stand = HeldFloor(world, prisoner, at);
        var marker = world.Fixtures.PositionMarker(cage.Id, stand) ?? cage.Position;
        float reach = cage.UseRange * FixtureRegistry.StillReachFactor;
        return Vector2.Distance(Flat(stand), Flat(marker)) < reach && world.Fixtures.OnCageFloor(cage, stand, world.Walkability);
    }

    /// <summary>
    /// Where a prisoner held at <paramref name="at"/> stands: on the floor under its own cage's use node nearest it
    /// (<see cref="FixtureRegistry.FloorMarker"/>), as it is held at the cage's origin, which can stand 17 to 19 over that floor (#1383).
    /// </summary>
    static Vector3 HeldFloor(World world, CharacterCold prisoner, Vector3 at) =>
        prisoner.InWhat is { } own && world.Fixtures.FloorMarker(own, at, world.Walkability) is { } floor ? at with { Y = floor.Y } : at;

    /// <summary>
    /// A get-out order: each character listed gets order 207 Escape cage through its queue (<see cref="CageEscape"/>), the queue cleared unless
    /// <see cref="OrderCommand.Queued"/>.
    /// </summary>
    void GetOutInput(World world, GetOutOrder getOut)
    {
        var table = world.Characters;
        foreach (var id in world.Ordered(getOut, getOut.Characters))
            if (table.TryResolveNext(id, out int s) && table.Cold(s) is { IsPlayer: true })
                PlayerOrders.Give(world, s, CageEscape.Order(world, s), getOut.Queued);
    }

    /// <summary>
    /// The cage branch of the quick click on a caged character of the player's (<see cref="CageClickOrder"/>): nothing unless the occupant is the
    /// player's and caged in a cage that is not; then the pick or the escape with Alt, else "Hold down the ALT key to pick the lock." on a locked
    /// cage and "Hold down the ALT key to escape the cage." on an unlocked one.
    /// </summary>
    void CageClickInput(World world, CageClickOrder click)
    {
        var table = world.Characters;
        if (world.Players.SeatOf(click)?.Faction is not { } seat) return;
        if (!table.TryResolveNext(click.Occupant, out int o) || table.Cold(o) is not { IsPlayer: true, IsImprisoned: true, InWhat: { } where }
            || world.Fixtures.Find(where) is not { Kind: FixtureKind.Cage } cage || cage.Owner == seat.Index)
        {
            return;
        }

        bool locked = FixtureRegistry.LocksIn(world, cage, table.Cold(o)!);
        if (!click.Alt)
        {
            world.Post(click, locked ? "Hold down the ALT key to pick the lock." : "Hold down the ALT key to escape the cage.");
            return;
        }

        if (locked) PickLockInput(world, PickOf(click));
        else GetOutInput(world, new GetOutOrder(click.Characters) { Tick = click.Tick, Seat = click.Seat });
    }

    /// <summary>
    /// The pick-lock order a quick click on a locked cage stands for, given by the same seat.
    /// </summary>
    static PickLockOrder PickOf(CageClickOrder click) =>
        new(click.Characters, click.Occupant) { Tick = click.Tick, Seat = click.Seat, Clicked = click.Clicked };

    /// <summary>
    /// The play speed of the picking clip: the lerp 0.55 to 2.0 over 0.01 x skill (<c>FUN_140015b63</c>, Verified literals).
    /// </summary>
    internal static float PickPlayRate(float skill) => 0.55f + (2.0f - 0.55f) * (skill * 0.01f);

    /// <summary>
    /// The clip a picker or cutter plays (<b>Verified</b>: <c>FUN_140359160</c> and <c>FUN_140359f80</c> ask <c>FUN_140520bc0</c> with the worker's
    /// own held-in building, its <c>+0x300</c>): the <c>animation lockpick</c> of the cage the worker itself is held in, else null (the animation
    /// system's medic clip). Never the target's: a free picker at a prisoner post kneels, it does not stand as one tied to it (#2532).
    /// </summary>
    static string? PickClipOf(CharacterCold c) => c.IsImprisoned ? c.CageClips.Lockpick : null;

    /// <summary>
    /// This update's picking work (<see cref="CharacterCold.PickWork"/>): the picker's clip (<see cref="PickClipOf"/>) at its
    /// <see cref="PickPlayRate"/>.
    /// </summary>
    static (long Tick, string? Clip, float Rate) PickWorkOf(World world, CharacterCold c) =>
        (world.Tick, PickClipOf(c), PickPlayRate(Lockpicking.Skill(c)));

    /// <summary>
    /// Stamps the picking clip on a cutter (Task_CutShackles' update, also Task_CutLock's, plays Task_PickLock's clip at its rate every update,
    /// <b>Verified</b> <c>FUN_140359f80</c>; #2090), unless this update goes to putting a weapon away (<see cref="Lockpicking.CutLock"/>), which
    /// plays none, as for a pick. Call it before the cut.
    /// </summary>
    static void StampCutWork(World world, CharacterCold c)
    {
        if (c.DrawnWeapon == WeaponKinds.None) c.PickWork = PickWorkOf(world, c);
    }

    /// <summary>
    /// The lock step: caged characters held, the doors and rounds, then the shackle, bash, forcing, door-lock and cage work, the escape goals'
    /// act-outs and the lock pickers.
    /// </summary>
    public void SlowWorld(World world)
    {
        world.Fixtures.HoldCaged(world);
        Doors(world);
        Rounds(world);
        ShackleWorkers(world);
        Bashers(world);
        ForcedLocks(world);
        DoorLockJobs(world);
        CageWorkers(world);
        Escapes.Step(world);
        LockPickers(world);
    }

    /// <summary>
    /// Each tick: a character in reach of the lock it picks (a prisoner where it stands) works it; one downed or carried, or whose lock is gone or
    /// out of a prisoner's reach, gives up, and one sent elsewhere on its walk there drops it.
    /// </summary>
    void LockPickers(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        foreach (int s in table.Slots(ColdColumn.PickingLock))
        {
            if (!next[s].Alive || table.Cold(s) is not { PickingLock: { } id } c) continue;
            if (world.Fixtures.Find(id) is not { } f || world.Offline.Frozen(f.Owner) || f.Kind == FixtureKind.Door && f.DoorBroken
                || c.Medical is { Incapacitated: true } || !c.CarriedBy.IsNone)
            {
                c.PickingLock = null;
                continue;
            }

            if (!c.IsImprisoned)
            {
                if (!AtWorkSpot(world, f, next[s], out var at, out float reach))
                {
                    // Still walking; another order (a new goal) or a failed path ends it.
                    if (Redirected(next[s], at, reach)) c.PickingLock = null;
                    continue;
                }

                if (next[s].Task == (byte)CharacterTask.GoTo) AtWork(world, s);
            }
            else if (!PrisonerReaches(world, c, f, next[s].Position))
            {
                c.PickingLock = null;
                continue;
            }

            if (c.StaggeredUntil > world.Tick) continue;   // a stagger interrupts the picking

            var work = PickWorkOf(world, c);
            var outcome = Picking.Step(world, s, f, world.TickSeconds, Crimes);
            if (outcome == PickOutcome.Sheathing) continue;

            c.PickWork = work;
            Picked(world, s, c, f, outcome);
        }
    }

    /// <summary>
    /// What one update of picking <paramref name="f"/> led to: open or picked, the work ends (the captive of a picked cage thanks the picker); a
    /// failed roll floats and the captive says so; a picker not skilled enough gives up.
    /// </summary>
    void Picked(World world, int s, CharacterCold c, Fixture f, PickOutcome outcome)
    {
        var table = world.Characters;
        var at = table.Next[s].Position;
        switch (outcome)
        {
            case PickOutcome.Open:
                c.PickingLock = null;
                world.EmitSound(SoundKind.Unlocked, s, at);
                break;
            case PickOutcome.Success:
                c.PickingLock = null;
                world.Fixtures.Touch(f);
                world.EmitSound(SoundKind.Unlocked, s, at);
                PickFloater(world, s, true);

                // Task_PickLock: the freed character to the picker, through the cut-in (FUN_140685730, Verified), still in its cage.
                if (f.Occupant is { IsNone: false } held && held != table.IdOf(s))
                {
                    StayFreeIfSlave(world, c.Faction, held);
                    world.Defer(new Dialogue.DialogueEvent(held, table.IdOf(s), UnlockMyCageOrShackles) { Tick = world.Tick + 1, CutIn = true });
                }

                break;
            case PickOutcome.Failed:
                PickFloater(world, s, false);

                // A failed roll: the captive says event 14.
                if (f.Occupant is { IsNone: false } caged && caged != table.IdOf(s))
                    world.Defer(new Dialogue.DialogueEvent(caged, table.IdOf(s), UnlockMyCageAttempt) { Tick = world.Tick + 1 });

                break;
            case PickOutcome.NotAllowed:
                c.PickingLock = null;
                SayPickRefused(world, c);
                break;
        }
    }

    /// <summary>
    /// Posts the original's failure line when a player character cannot pick a lock: state 38 (<c>hasOneWorkingArm</c>, <c>FUN_140998470</c>,
    /// <b>Verified</b>) gives "My arms are messed up..."; states 166 and 167 (<c>FUN_1408ca230</c>, <c>FUN_1408ca120</c>) give "I'm not skilled
    /// enough...".
    /// </summary>
    static void SayPickRefused(World world, CharacterCold c)
    {
        if (!c.IsPlayer) return;
        Say(world, c, c.Medical?.Aggregates().BothArmsDisabled == true ? "My arms are messed up..." : "I'm not skilled enough...");
    }

    /// <summary>
    /// A pick roll's result floating over the picker, any picker, after every roll (Task_PickLock update <c>FUN_140359160</c>, <b>Verified</b>):
    /// "Pick success!" or "Pick failed".
    /// </summary>
    static void PickFloater(World world, int s, bool success)
    {
        world.Floaters?.Enqueue(Floater.Pick(world.Characters.IdOf(s), world.Characters.Next[s].Position, success));
    }

    /// <summary>
    /// Posts a character's own line as "name: line" (a lock worker's "It's locked."). The line is a game msgid looked up on its own, so every
    /// language with a game catalogue shows it translated; the "{1}: {2}" frame is Meitou's.
    /// </summary>
    internal static void Say(World world, CharacterCold c, string line) => world.PostAbout(c, Line(world, c, line));

    /// <summary>
    /// The text <see cref="Say"/> posts, for a notice that goes somewhere else than to the character's own player.
    /// </summary>
    internal static string Line(World world, CharacterCold c, string line) =>
        Loc.Tr("{1}: {2}", world.ShownName(c, ShownPlace.Notice), Loc.Tr(line));
}