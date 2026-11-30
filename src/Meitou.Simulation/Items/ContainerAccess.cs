using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Items;

/// <summary>
/// Open a container (<see cref="Locks.Fixture.Id"/>): the nearest of the characters (the selection when empty) who may walks to it and its window
/// opens. A locked one not the player's: with <paramref name="Alt"/> its lock is picked (76 PICK_LOCK), else the hint and a walk to it; another
/// faction's BF_SHOP one without Alt: the steal hint and a walk.
/// </summary>
public sealed record OpenContainerOrder(IReadOnlyList<CharacterId> Characters, string Fixture, bool Alt = false) : OrderCommand;

/// <summary>
/// Closes the open container's window.
/// </summary>
public sealed record CloseContainer : SimCommand;

/// <summary>
/// Opening a container of a building's interior (docs/game/locks.md "Containers"): a character walks up to it, its inventory shows in a window
/// beside the character's, and items are moved with <see cref="Production.PutInMachine"/> / <see cref="Production.TakeFromMachine"/> addressed by
/// the fixture id. <b>Engine choices</b>: the reach, a locked one refusing. Any container takes what is put in, a shop's stock one too; taking
/// from another faction's is stealing (<see cref="Crime.CrimeSystem.Steal"/>).
/// </summary>
public static class ContainerAccess
{
    /// <summary>
    /// A character opens or uses a container within this distance of it (an engine choice).
    /// </summary>
    public const float ContainerReach = 20;

    /// <summary>
    /// How far above or below a container a character may stand to open or use it (engine choice: a storey is about 66).
    /// </summary>
    public const float ContainerFloorSlack = 20;

    /// <summary>
    /// How far (X/Z) a character may be from a container it puts into or takes from: the original's limit for an item moved out of a character's
    /// inventory (60; out of a building's, its bounds radius + 40, which a chest's is close to; docs/game/economy.md "Trading range").
    /// </summary>
    public const float TradingRange = 60;

    /// <summary>
    /// An <see cref="OpenContainerOrder"/>: the nearest character who may goes to the container with an order <paramref name="owner"/> gives.
    /// </summary>
    internal static void OpenContainerInput(World world, Items.OpenContainerOrder order, IOrderOwner owner)
    {
        if (GroundBags.Find(world, order.Fixture) is not { } fixture) return;
        var table = world.Characters;
        int best = -1;
        float bestDistance = float.MaxValue;
        bool own = fixture.Owner == world.Player.Faction;
        bool theirs = fixture.Owner >= 0 && !own;
        bool locked = fixture.Lock is { EffectivelyLocked: true };

        // A locked container not the player's, an unowned one too, is picked (76) with Alt (the original's FUN_1407fc6e0 tests only the player's
        // ownership, FUN_140546dd0); the rest is 26 Loot (the original's container order), or a 29 walk to it.
        var row = locked && !own && order.Alt ? Meitou.Data.Gameplay.Ai.TaskType.PickLock : Meitou.Data.Gameplay.Ai.TaskType.LootTarget;
        foreach (var id in order.Characters.Count > 0 ? order.Characters : world.Player.Selection.ToArray())
        {
            if (!table.TryResolveNext(id, out int s)
                    || table.Cold(s) is not { Medical.Incapacitated: false, Inventory: not null, IsImprisoned: false } c
                            || !c.CarriedBy.IsNone
                || !TaskStart.Eligible(world, c, row)) continue;
            float d = Vector2.Distance(Flat(table.Next[s].Position), Flat(fixture.Position));
            if (d < bestDistance) (best, bestDistance) = (s, d);
        }
        if (best < 0) return;
        InventoryPause.Told(world, best);
        var walker = table.Cold(best)!;
        if (locked)
        {
            if (own)
            {
                world.Post($"{world.ShownName(walker, ShownPlace.Notice)}: It's locked.");
                return;
            }

            // Without Alt: the hint and a walk to it.
            if (!order.Alt) world.Post("Hold down the ALT key to pick the lock.");
            PlayerOrders.Give(world, best, ContainerOrder(world, owner, row, fixture, walkOnly: !order.Alt), order.Queued);
            return;
        }
        if (fixture.Function == Meitou.Data.World.TownBuildings.ShopFunction && !order.Alt && theirs)
        {
            // Another faction's BF_SHOP container (9) without Alt: the original's hint and a move (FUN_1407fc6e0); with Alt (the menu's Loot) the
            // walker steals from it. Its other containers, a shop's stock ones too, open without Alt (#784).
            world.Post("Hold down the ALT key to steal items");
            PlayerOrders.Give(world, best, ContainerOrder(world, owner, row, fixture, walkOnly: true), order.Queued);
            return;
        }
        PlayerOrders.Give(world, best, ContainerOrder(world, owner, row, fixture, walkOnly: false), order.Queued);
    }

    /// <summary>
    /// The order to open (26) or pick (76) a container, given by <paramref name="owner"/>; or only to walk to it (<paramref name="walkOnly"/>): a
    /// 29 move there (the original's walk without Alt, made at the zero point, <c>FUN_1407fc6e0</c>).
    /// </summary>
    static OrderEntry ContainerOrder(World world, IOrderOwner owner, Meitou.Data.Gameplay.Ai.TaskType row, Locks.Fixture fixture, bool walkOnly) =>
        walkOnly && world.SystemOf<MovementSystem>() is { } movement
            ? new(Meitou.Data.Gameplay.Ai.TaskType.MoveCusOrdered, movement) { Point = fixture.Position }
            : new(row, owner) { Site = fixture.Id, Point = fixture.Position };

    /// <summary>
    /// The start of a container order: the walk to it, or, in reach on its floor, the opening where the character stands.
    /// </summary>
    internal static void StartContainer(World world, int slot, OrderEntry order)
    {
        var request = new TaskRequest(CharacterTask.GoTo, order.Row, TaskSource.Order) { Site = order.Site, Point = order.Point,
                Detail = order.Detail };
        var at = world.Characters.Next[slot].Position;
        bool walk = order.Row != Meitou.Data.Gameplay.Ai.TaskType.LootTarget
            || !InReach(world, slot, order.Site, at, order.Point);
        TaskStart.Start(world, slot, walk ? request : request with { Task = CharacterTask.Idle });

        // In reach the window opens at once, so also while paused (the order applies between ticks), as the original's loot task start opens it.
        var player = world.Player;
        if (!walk && player.OpeningContainer is { } wanted && wanted == order.Site && player.ContainerWalker == world.Characters.IdOf(slot))
            Open(world, slot, wanted);
    }

    /// <summary>
    /// Each tick: the walker in reach opens its container; one given another order, downed or gone gives up. An open window stays until the
    /// player closes it; it closes when its opener is down or gone.
    /// </summary>
    internal static void ContainerWorkers(World world)
    {
        var player = world.Player;
        var table = world.Characters;
        if (player.OpeningContainer is { } wanted)
        {
            if (GroundBags.Find(world, wanted) is not { } fixture || !table.TryResolveNext(player.ContainerWalker, out int s)
                    || table.Cold(s) is not { Medical.Incapacitated: false } || !table.Cold(s)!.CarriedBy.IsNone)
                player.OpeningContainer = null;
            else
            {
                var at = Flat(fixture.Position);
                if (InReach(world, s, wanted, table.Next[s].Position, fixture.Position))
                {
                    if (table.Next[s].Task == (byte)CharacterTask.GoTo) Arrive(table, s, wanted);
                    Open(world, s, wanted);
                }
                else if (table.Next[s].Task != (byte)CharacterTask.GoTo || Vector2.Distance(table.Next[s].Goal, at) > ContainerReach)
                    player.OpeningContainer = null;
            }
        }
        if (player.OpenContainer is { } open)
        {
            // The original has no walk-away test: the windows stay until the player closes them (docs/game/locks.md "Containers"); only an opener
            // who is down or gone closes it here.
            int o = -1;
            bool keep = GroundBags.Find(world, open) is not null && table.TryResolveNext(player.ContainerOpener, out o)
                    && table.Cold(o) is { Medical.Incapacitated: false };
            if (!keep) player.OpenContainer = null;

            // Its opener's pause ends when combat breaks it; the window stays open, as the original's.
            else if (Holds(world, o, open) && InventoryPause.CombatEnds(world, o, table.Cold(o)!)) TaskStart.End(world, o, TaskEnd.Done);
        }
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> at <paramref name="at"/> reaches container <paramref name="site"/> at <paramref name="point"/>:
    /// within <see cref="ContainerReach"/> on its floor, or where the mod that has it lets it reach (<see cref="IContainerSource.Reaches"/>).
    /// </summary>
    static bool InReach(World world, int slot, string? site, Vector3 at, Vector3 point) =>
        site is not null && ContainerSources.Reaches(world, slot, site)
        || Vector2.Distance(Flat(at), Flat(point)) <= ContainerReach && SameFloor(at, point);

    /// <summary>
    /// Whether the character in <paramref name="slot"/> still stands at the open container <paramref name="id"/> on the order that opened it (row 26
    /// in place): its pause (<see cref="InventoryPause"/>), which the order holds until the window closes.
    /// </summary>
    internal static bool Holds(World world, int slot, string id) =>
        world.Player.OpenContainer == id && world.Player.ContainerOpener == world.Characters.IdOf(slot)
        && world.Characters.Next[slot].Task == (byte)CharacterTask.Idle
        && world.Characters.Cold(slot)!.Running is { Row: Meitou.Data.Gameplay.Ai.TaskType.LootTarget, Source: TaskSource.Order } run
        && run.Site == id;

    /// <summary>
    /// The walker in <paramref name="slot"/> stops at container <paramref name="id"/>: its order's walk becomes the work in place
    /// (<see cref="CharacterTask.Idle"/>), as an opening in reach starts it (<see cref="StartContainer"/>), so the order runs on while the window
    /// is open (<see cref="Holds"/>).
    /// </summary>
    static void Arrive(CharacterTable table, int slot, string id)
    {
        var cold = table.Cold(slot)!;

        if (cold.Running is { Row: Meitou.Data.Gameplay.Ai.TaskType.LootTarget, Source: TaskSource.Order, Task: CharacterTask.GoTo } run
                && run.Site == id)
        {
            cold.Running = run with { Task = CharacterTask.Idle };
        }

        TaskStart.Stand(table, slot);
    }

    /// <summary>
    /// The window of container <paramref name="id"/> opens for the walker in <paramref name="slot"/>.
    /// </summary>
    static void Open(World world, int slot, string id)
    {
        var player = world.Player;
        (player.OpenContainer, player.ContainerOpener, player.OpeningContainer) = (id, player.ContainerWalker, null);
        world.EmitSound(SoundKind.Inspected, slot, world.Characters.Next[slot].Position);
        InventoryPause.Focus(world, slot);
    }

    /// <summary>
    /// Whether two points are within <see cref="ContainerFloorSlack"/> of each other in height: a character at <paramref name="a"/> is on the floor
    /// of a container at <paramref name="b"/>, for opening it and for working its lock (<c>LockSystem.AtWorkSpot</c>).
    /// </summary>
    internal static bool SameFloor(Vector3 a, Vector3 b) => MathF.Abs(a.Y - b.Y) <= ContainerFloorSlack;

    /// <summary>
    /// The container Take/Put address by <paramref name="site"/> (a fixture id) and the character, when it is open and the character is in reach;
    /// posts "Out of trading range." otherwise (<see cref="TradingRange"/>). Null when <paramref name="site"/> is not a container. Any character with
    /// an inventory: <c>Task_Loot_Order</c>'s start queues the window for whoever runs it, with no faction test (<c>FUN_140354dc0</c> →
    /// <c>FUN_140791830</c> kind 3, <b>Verified</b>), so an NPC opener's window moves items too.
    /// </summary>
    internal static Locks.Fixture? ContainerFor(World world, string site, CharacterId who, out CharacterCold? cold)
    {
        cold = null;
        if (GroundBags.Find(world, site) is not { } f) return null;
        var table = world.Characters;
        if (!table.TryResolveNext(who, out int slot) || table.Cold(slot) is not { Inventory: not null } c)
            return f;
        if (Vector2.Distance(Flat(table.Next[slot].Position), Flat(f.Position)) > TradingRange)
        {
            world.Post("Out of trading range.");
            return f;
        }
        cold = c;
        return f;
    }

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);
}
