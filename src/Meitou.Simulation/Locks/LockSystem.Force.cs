using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Locks;

/// <summary>
/// How a fixture's lock is forced by the player's context-menu verbs: Use Tools (285, cut with a tool), Use Strength (286, break) and Smash (226,
/// bash a door).
/// </summary>
public enum LockForce : byte
{
    /// <summary>
    /// Use Tools (285): cut with a tool.
    /// </summary>
    Tools,
    /// <summary>
    /// Use Strength (286): break it.
    /// </summary>
    Strength,
    /// <summary>
    /// Smash (226): bash a door.
    /// </summary>
    Smash
}

/// <summary>
/// Force the lock of a door, container or cage (<see cref="Fixture.Id"/>): each of the characters (the selection when empty) who may walks to it and
/// cuts it (Task_CutLock, needs a tool), breaks it by strength (Task_BruteForceLock) or, for a door, bashes it with its weapon (Task_BashDoor). A
/// prisoner forces a cage's lock where it is held: its own, or another in its reach (<c>LockSystem.PrisonerReaches</c>).
/// </summary>
public sealed record ForceLockOrder(IReadOnlyList<CharacterId> Characters, string Fixture, LockForce Force) : OrderCommand;

/// <summary>
/// The player's orders to cut, break or bash a lock (docs/game/locks.md "Cutting and breaking"): the same rules as the shackle versions, on a
/// fixture's lock. The pending crime of every update is the picking crime (<see cref="Lockpicking"/>); bashing reuses the NPC bashers
/// (LockSystem.Bash.cs), without their need for an attack target.
/// </summary>
public sealed partial class LockSystem
{
    /// <summary>
    /// The force-lock order: every player character able to forces the locked fixture's lock (a smash only on a door that stands), as the original's
    /// dispatch gives it to the whole selection (<c>FUN_1407fa650</c>). Those without the tool or weapon stay as they are; when that is all of them, one
    /// says so (engine choice).
    /// </summary>
    void ForceInput(World world, ForceLockOrder order)
    {
        if (world.Fixtures.Find(order.Fixture) is not { } fixture || fixture.Lock is not { EffectivelyLocked: true }
            || world.Offline.Frozen(fixture.Owner) || order.Force == LockForce.Smash && fixture.Kind != FixtureKind.Door)
            return;

        if (fixture.Kind == FixtureKind.Door && fixture.DoorBroken) return;
        var table = world.Characters;
        bool given = false;
        CharacterCold? unable = null;
        foreach (var id in world.Ordered(order, order.Characters))
        {
            if (!table.TryResolveNext(id, out int s) || table.Cold(s) is not { Medical.Incapacitated: false } c
                    || c.IsImprisoned && !PrisonerReaches(world, c, fixture, table.Next[s].Position) || !c.CarriedBy.IsNone
                    || !TaskStart.Eligible(world, c, RowOf(order.Force)))
                continue;

            if (!HasMeans(c, order.Force))
            {
                unable ??= c;
                continue;
            }

            // A door without a published spot cannot be struck.
            if (order.Force == LockForce.Smash && (world.Fixtures.DoorSpotOf(fixture) is null || SmashRefused(c, fixture))) continue;

            given |= StartWork(world, s, c.IsImprisoned ? CharacterTask.Idle : CharacterTask.GoTo, RowOf(order.Force), fixture.Id, detail: order.Force,
                queued: order.Queued);
        }

        if (given || unable is null) return;
        world.Post(order, Line(world, unable, order.Force == LockForce.Smash ? Loc.Mark("I need a weapon to smash that") : "I don't have any tools"));
    }

    /// <summary>
    /// Whether <paramref name="c"/> has what <paramref name="force"/> takes: a tool to cut (285); a weapon to smash (226, Task_BashDoor; an animal's
    /// natural one counts); breaking by strength takes nothing.
    /// </summary>
    static bool HasMeans(CharacterCold c, LockForce force) => force switch
    {
        LockForce.Tools => Lockpicking.BestTool(c) is not null,
        LockForce.Smash => c.Fighter is { } fighter && (fighter.IsAnimal || !fighter.Unarmed),
        _ => true,
    };

    /// <summary>
    /// Row 226's own conditions (!70 isObjectMine, !128 isAlly): a door of the smasher's faction or of an ally's is never smashed on an order.
    /// </summary>
    bool SmashRefused(CharacterCold walker, Fixture door) =>
        door.Owner == walker.Faction || Combat?.Relations is { } r && r.Contains(walker.Faction) && r.Contains(door.Owner)
                && r.IsAlly(walker.Faction, door.Owner);

    /// <summary>
    /// Each tick: a character in reach of the lock it was ordered to force cuts or breaks it; one given another order, downed or gone gives up.
    /// </summary>
    void ForcedLocks(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        foreach (int s in table.Slots(ColdColumn.ForcingLock))
        {
            if (!next[s].Alive || table.Cold(s) is not { ForcingLock: { } id } c) continue;
            if (world.Fixtures.Find(id) is not { } f || f.Lock is not { EffectivelyLocked: true } || world.Offline.Frozen(f.Owner)
                    || f.Kind == FixtureKind.Door && f.DoorBroken || c.Medical is { Incapacitated: true } || !c.CarriedBy.IsNone
                    || c.IsImprisoned && !PrisonerReaches(world, c, f, next[s].Position))
            {
                c.ForcingLock = null;
                continue;
            }

            if (!c.IsImprisoned && !AtForcedLock(world, s, c, f)) continue;
            if (c.Force == LockForce.Strength)
            {
                c.ForcingLock = null;
                if (Picking.Break(world, s, f, Crimes))
                    BruteForced(world, s, c, f.Kind == FixtureKind.Cage ? f.Occupant : CharacterId.None);
                else if (c.IsPlayer) Say(world, c, "I'm not strong enough to do that");
                continue;
            }

            if (Lockpicking.BestTool(c) is null)
            {
                c.ForcingLock = null;
                if (c.IsPlayer) Say(world, c, "I don't have any tools");
                continue;
            }

            StampCutWork(world, c);
            if (Picking.CutLock(world, s, f, world.TickSeconds, Crimes))
            {
                c.ForcingLock = null;
                Freed(world, s, c, f.Kind == FixtureKind.Cage ? f.Occupant : CharacterId.None, "Shackles broken!");
            }
        }
    }

    /// <summary>
    /// Whether the walker in <paramref name="s"/> is in reach of the lock it forces (it then stands to work); still walking otherwise, where another
    /// order (a new goal) or a failed path ends the work.
    /// </summary>
    static bool AtForcedLock(World world, int s, CharacterCold c, Fixture f)
    {
        var next = world.Characters.Next;
        if (!AtWorkSpot(world, f, next[s], out var at, out float reach))
        {
            if (Redirected(next[s], at, reach)) c.ForcingLock = null;
            return false;
        }

        if (next[s].Task == (byte)CharacterTask.GoTo) AtWork(world, s);
        return true;
    }
}
