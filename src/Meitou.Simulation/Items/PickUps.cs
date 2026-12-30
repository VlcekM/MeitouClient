using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Items;

/// <summary>
/// Pick up a ground item (<see cref="GroundItems"/> id): the nearest of the characters (the selection when empty) who may walks to it and puts it
/// in its inventory.
/// </summary>
public sealed record PickUpItemOrder(IReadOnlyList<CharacterId> Characters, int Item) : OrderCommand
{
    /// <summary>
    /// Alt was held (the original's steal modifier, <c>DAT_142133462</c>): another faction's item is taken only then; without it the order is the
    /// hint "Hold down the ALT key to steal items" and a walk to the item (<c>FUN_1407fc440</c>).
    /// </summary>
    public bool Alt { get; init; } = true;
}

/// <summary>
/// The ground item a pick-up order names: its <see cref="GroundItems"/> id and the item itself, which keeps its identity once taken (a stack topped up
/// into another is left with no units), so state 3 can tell one in the character's inventory from one another took (<see cref="Ai.RowStates"/>).
/// </summary>
public sealed record GroundPick(int Id, ItemInstance Item);

/// <summary>
/// Picking up loose items (docs/simulation.md "Ground items"): walk to the item, then into the inventory (<see cref="Items.Inventory.Add"/>), or
/// a message when it has no room. The pick-up starts through <see cref="TaskStart.Start"/> as row 3 "Collecting item", the walk to a container as
/// 26 "Looting" on a site (the original's container order), which this handles (the player system registers both,
/// <see cref="PlayerSystem.RegisterTasks"/>).
/// </summary>
public sealed class PickUps : ITaskHandler, IOrderOwner
{
    /// <summary>
    /// A pick-up of the ground item in <see cref="TaskRequest.Detail"/> (row 3), or the walk to the container <see cref="TaskRequest.Site"/> to open
    /// it (26 Loot on a site).
    /// </summary>
    void ITaskHandler.Start(World world, int slot, in TaskRequest request)
    {
        var table = world.Characters;
        var walker = table.Cold(slot)!;
        if (request.Detail is int item)
        {
            walker.PickingLock = null;
            walker.Shackles = null;
            (walker.PickingUpItem, walker.FetchingFood) = (item, false);
            if (request.Task == CharacterTask.GoTo)
                MovementSystem.GoToFloor(world, slot, MovementSystem.ItemApproach(world, request.Point), MoveStart.Start(walker));
            return;
        }
        var seat = WalkSeat(world, walker, request.Site);
        walker.PickingLock = null;
        walker.Shackles = null;
        walker.PickingUpItem = null;
        seat.OpenContainer = null;
        seat.OpeningContainer = request.Site;
        seat.ContainerWalker = table.IdOf(slot);
        if (request.Task == CharacterTask.GoTo)
            MovementSystem.GoToFloor(world, slot, request.Point, MoveStart.Start(walker));
    }

    /// <summary>
    /// The seat a walk of <paramref name="walker"/> to open the container <paramref name="site"/> is for: the seat that gave the order it is on, else
    /// the first seat of its faction (a goal's walk, which no seat gave).
    /// </summary>
    static PlayerSeat WalkSeat(World world, CharacterCold walker, string? site) =>
        walker.OrderQueue.StartedAt(site) is { } order && world.Players.Seat(order.Seat) is { } given ? given : world.Players.SeatOrFirst(walker);

    /// <summary>
    /// A pick-up or a walk to a container that another task replaces or the Stop order ends is given up.
    /// </summary>
    void ITaskHandler.End(World world, int slot, CharacterTask task, TaskEnd reason)
    {
        var table = world.Characters;
        table.Cold(slot)!.PickingUpItem = null;
        foreach (var seat in world.Players.Seats)
        {
            if (seat.OpeningContainer is not null && seat.ContainerWalker == table.IdOf(slot)) seat.OpeningContainer = null;
        }
    }

    /// <summary>
    /// The act-out a pick-up or a container's opening works in where the character stands (<see cref="CharacterTask.Idle"/>) is done once the
    /// item is taken, or the container opened and its window closed again (the pause, <see cref="InventoryPause"/>).
    /// </summary>
    bool ITaskHandler.Done(World world, int slot, CharacterTask task)
    {
        var table = world.Characters;
        if (table.Next[slot].Task != (byte)task) return true;
        return task == CharacterTask.Idle && table.Cold(slot)!.PickingUpItem is null
                && !ContainerAccess.Walks(world, slot) && !ContainerAccess.HoldsAny(world, slot);
    }

    /// <summary>
    /// A walker takes the item within this distance of it on the ground plane (an engine choice).
    /// </summary>
    public const float PickUpReach = 15;

    /// <summary>
    /// And within this height of it (engine choice, #901): an item on the level above or below is not taken through the floor. The original's
    /// arrival at a loose item tests no height (docs/game/buildings-production.md "Work distance"); its walk to the floor under the item is
    /// <see cref="MovementSystem.ItemApproach"/>.
    /// </summary>
    public const float PickUpHeight = 20;

    /// <summary>
    /// Whether a walker at <paramref name="walker"/> can reach an item at <paramref name="item"/> (<see cref="PickUpReach"/>, <see cref="PickUpHeight"/>).
    /// </summary>
    public static bool InReach(Vector3 walker, Vector3 item) =>
        Vector2.Distance(Flat(walker), Flat(item)) <= PickUpReach && MathF.Abs(walker.Y - item.Y) < PickUpHeight;

    /// <summary>
    /// Whether the walker's walk to the item has ended at its goal (<see cref="WalkEnd.Finished"/>, a goal within <see cref="PickUpReach"/> of the
    /// item): the original's <c>isAtLocation</c> also holds once the mover is done, whatever the height, so an item on a high shelf is taken from the
    /// floor below it (#990).
    /// </summary>
    static bool WalkedTo(in CharacterHot n, CharacterCold c, Vector3 item) =>
        n.Task != (byte)CharacterTask.GoTo && c.WalkEnd == WalkEnd.Finished && Vector2.Distance(n.Goal, Flat(item)) <= PickUpReach;

    /// <summary>
    /// The player's animals take a pick-up order on a loose item into their bags (the Advanced setting "Animals pick up items", off by default).
    /// The original's row 3 registers animals and its pick-up puts any item but a limb into the inventory (docs/game/character-stats.md "Mouth"),
    /// so off is a Meitou choice; a limb for an animal's mouth is always taken.
    /// </summary>
    public bool AnimalsPickUp { get; set; }

    /// <summary>
    /// Whether <paramref name="c"/> may take a pick-up order on <paramref name="item"/>: anyone but an animal, which only with
    /// <see cref="AnimalsPickUp"/> or a limb for its mouth.
    /// </summary>
    bool MayPickUp(CharacterCold c, Items.ItemInstance item) => AnimalsPickUp || !SquadRegistry.IsAnimal(c)
            || Items.FeedSystem.IsMouthPickUp(c, item);

    /// <summary>
    /// Gives the pick-up order to the nearest of the order's characters (else the selection) that may take the item; for another faction's item
    /// without ALT, a message and only a walk there.
    /// </summary>
    internal void PickUpInput(World world, Items.PickUpItemOrder order)
    {
        if (world.Players.SeatOf(order) is not { } seat || world.GroundItems.Find(order.Item) is not { } item) return;
        if (Trading.BlueprintReading.Refuses(world, item.Item, seat.Faction)) return;
        var table = world.Characters;
        bool walkOnly = !order.Alt && item.OwnedBy >= 0 && item.OwnedBy != seat.Faction.Index;
        if (walkOnly) world.Post(order, "Hold down the ALT key to steal items");
        int best = -1;
        float bestDistance = float.MaxValue;
        foreach (var id in world.Ordered(order, order.Characters))
        {
            if (!table.TryResolveNext(id, out int s)
                    || table.Cold(s) is not { Medical.Incapacitated: false, Inventory: not null, IsImprisoned: false } c
                            || !c.CarriedBy.IsNone
                || !TaskStart.Eligible(world, c, Meitou.Data.Gameplay.Ai.TaskType.Pickup) || !MayPickUp(c, item.Item)) continue;
            float d = Vector2.Distance(Flat(table.Next[s].Position), Flat(item.Position));
            if (d < bestDistance) (best, bestDistance) = (s, d);
        }
        if (best < 0) return;
        if (walkOnly && world.SystemOf<MovementSystem>() is { } movement)
        {
            var at = MovementSystem.ItemApproach(world, item.Position);
            PlayerOrders.Give(world, best, new OrderEntry(Meitou.Data.Gameplay.Ai.TaskType.MoveCusOrdered, movement) { Point = at }, order.Queued);
        }
        else if (!walkOnly)
        {
            var pick = new GroundPick(item.Id, item.Item);
            PlayerOrders.Give(world, best, new OrderEntry(Meitou.Data.Gameplay.Ai.TaskType.Pickup, this) { Point = item.Position, Detail = pick },
                    order.Queued);
        }
    }

    /// <summary>
    /// Collecting an item (row 3) or opening (26) or picking (76) a container, or opening a machine (26): the item, container or machine is still
    /// there (<see cref="ContainerAccess.PlaceOf"/>; else the order leaves the queue), and a character that is awake, not caged or carried and has an inventory takes it. A container's order is anyone's: its act-out opens
    /// the container window (<see cref="ContainerAccess.StartContainer"/>) for whoever runs it, as <c>Task_Loot_Order</c>'s start opens the
    /// interface's loot window with no faction test (<c>FUN_140354dc0</c>, <b>Verified</b>).
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order)
    {
        var c = world.Characters.Cold(slot)!;
        if (order.Detail is GroundPick pick ? world.GroundItems.Find(pick.Id) is null
                : order.Site is null || ContainerAccess.PlaceOf(world, order.Site) is null)
            return OrderCheck.Gone;
        return c is { Medical.Incapacitated: false, Inventory: not null, IsImprisoned: false } && c.CarriedBy.IsNone ? OrderCheck.Run
                : OrderCheck.Blocked();
    }

    /// <summary>
    /// An order opening a town's machine makes it, as the live command does (<see cref="ContainerAccess"/>): a bench has none until an order names
    /// it.
    /// </summary>
    void IOrderOwner.Restored(World world, OrderEntry order)
    {
        if (order.Site is { } site && Production.ProductionSystem.IsTownWork(site))
            world.SystemOf<Production.ProductionSystem>()?.OrderedMachineSite(world, site);
    }

    /// <summary>
    /// A pick-up walks to the item, or within reach takes it where the character stands; a container order walks to it or opens it
    /// (<see cref="ContainerAccess.StartContainer"/>).
    /// </summary>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        if (order.Detail is not GroundPick pick)
        {
            ContainerAccess.StartContainer(world, slot, order);
            return;
        }
        bool far = !InReach(world.Characters.Next[slot].Position, order.Point);
        TaskStart.Start(world, slot,
                new TaskRequest(far ? CharacterTask.GoTo : CharacterTask.Idle, Meitou.Data.Gameplay.Ai.TaskType.Pickup,
                        TaskSource.Order) { Point = order.Point, Detail = pick.Id });
    }

    /// <summary>
    /// Saved: a container order (kind 0); a pick-up of a ground item names a runtime id and is not saved.
    /// </summary>
    int IOrderOwner.SaveKind(OrderEntry order) => order.Detail is null && !GroundBags.IsKey(order.Site) ? 0 : -1;
    /// <inheritdoc/>
    object? IOrderOwner.LoadDetail(World world, CharacterId self, Meitou.Data.Gameplay.Ai.TaskType row, int kind, CharacterId target) => null;

    /// <summary>
    /// Each tick: a walker in reach takes its item; one whose item is gone, who was given another goal or stopped, or who is down gives up. Gear
    /// worn from the ground re-dresses through <paramref name="assembly"/> (null: the looks stay).
    /// </summary>
    internal static void PickUpWorkers(World world, CharacterAssembly? assembly)
    {
        var table = world.Characters;
        var next = table.Next;
        foreach (int s in table.Slots(ColdColumn.PickingUpItem))
        {
            if (!next[s].Alive || table.Cold(s) is not { PickingUpItem: { } id } c) continue;
            if (world.GroundItems.Find(id) is not { } item || c.Medical is { Incapacitated: true } || !c.CarriedBy.IsNone
                    || c.Inventory is not { } inventory)
            {
                c.PickingUpItem = null;
                continue;
            }
            if (!InReach(next[s].Position, item.Position) && !WalkedTo(next[s], c, item.Position))
            {
                if (next[s].Task != (byte)CharacterTask.GoTo || Vector2.Distance(next[s].Goal, Flat(item.Position)) > PickUpReach)
                    c.PickingUpItem = null;
                continue;
            }
            bool fetch = c.FetchingFood;
            (c.PickingUpItem, c.FetchingFood) = (null, false);
            if (next[s].Task == (byte)CharacterTask.GoTo) TaskStart.Stand(table, s);

            // Fetched food is checked again on arrival: after a load a shop slot claims its loose items only once its building is set up, so the food
            // can turn out to be the shop's, and the animal leaves it rather than steal it.
            if (fetch && !Items.FeedSystem.FreeMeal(world, item, c)) continue;

            // An animal takes a limb in its mouth and eats it later; one with no mouth point leaves it on the ground
            // (docs/game/character-stats.md "Eating", "Mouth"), or with Animals eat severed limbs eats one it fetched to eat where it lies.
            if (Items.FeedSystem.IsMouthPickUp(c, item.Item))
            {
                TakeInMouth(world, s, c, item, fetch);
                continue;
            }

            // Under Learn in place a blueprint, or a bag holding one, stays where it lies (Trading.BlueprintReading).
            if (Trading.BlueprintReading.Pinned(world, item.Item)) continue;

            // War rules keep non-war clans from stealing each other's owned loose items outside the PvP zone.
            if (item.OwnedBy >= 0 && item.OwnedBy != c.Faction && ClanShield.ShieldsProperty(world, c, item.OwnedBy, next[s].Position)) continue;

            // Another faction's item is stolen from its owner (the "Steal" pick-up); what stays on the ground keeps its old mark.
            int before = item.Item.Quantity;
            var mark = item.Item.Mark;
            if (item.OwnedBy >= 0 && item.OwnedBy != c.Faction) item.Item.Mark = OwnerMark(world, item);
            var owner = item.Item.Mark.Owner;

            // What does not fit stays on the ground (Inventory.Add leaves it in the item); gear or a bag that does not fit is worn when its slot
            // is free.
            bool wear = false;
            if (Stow(world, inventory, item.Item, c, fetch) || item.Item.Quantity == before
                && (wear = Items.InventoryCommands.TryEquip(inventory, item.Item, c)
                        || Items.InventoryCommands.TryWearBag(inventory, item.Item, c)))
            {
                world.GroundItems.Take(id);

                // Task_Pickup: another faction's item taken inside a building is a Theft.
                if (item.OwnedBy >= 0 && item.OwnedBy != c.Faction && world.Sight.BuildingOf(s) is { } inside)
                {
                    // Dropping stolen goods preserves their mark. Only a new theft earns experience.
                    bool newTheft = mark.Faction != item.OwnedBy;
                    world.SystemOf<Crime.CrimeSystem>()?.StolePickUp(world, s, item.OwnedBy, owner, inside, newTheft);
                }

                if (wear) assembly?.RefreshEquipment(c);
                world.EmitSound(SoundKind.PickedUp, s, next[s].Position);

                // Food fetched to eat (259) is bitten at once, as a food run's take (FeedSystem.EatNow).
                if (fetch) Items.FeedSystem.EatNow(world, s);
            }
            else
            {
                item.Item.Mark = mark;

                // Task_Pickup sounds when any of the stack went in; fetched food that went in is bitten at once, as above.
                if (item.Item.Quantity < before)
                {
                    world.EmitSound(SoundKind.PickedUp, s, next[s].Position);
                    if (fetch) Items.FeedSystem.EatNow(world, s);
                }

                // The notice is for the player's own characters (engine choice): an NPC or animal whose goal keeps trying an item it has no
                // room for (ground food, a weapon while unarmed) would post it at every try (#683).
                if (c.IsPlayer) world.PostAbout(c, $"{world.ShownName(c, ShownPlace.Notice)}: Not enough room in my inventory");
            }
        }
    }

    /// <summary>
    /// A picked-up item into the grids (<see cref="Items.Inventory.Add"/>), into the backpack first for a player character with
    /// <see cref="World.TakeIntoBackpack"/>; a live animal's shut grid (<see cref="Items.InventoryCommands.MainClosed"/>) leaves its bag, then the
    /// grid only for food it <paramref name="fetch"/>es to eat (<see cref="CharacterCold.FetchingFood"/>).
    /// </summary>
    static bool Stow(World world, Items.Inventory inventory, Items.ItemInstance item, CharacterCold c, bool fetch)
    {
        // A container holding items never goes into the bag (InventoryCommands.FitsInBag).
        var bag = Items.InventoryCommands.FitsInBag(item, inventory.Backpack) ? inventory.Backpack?.Contents : null;

        // Food fetched to eat (259 Picking up food) goes in even with no bag: a bagless dog eats meat dropped beside it in the original.
        if (Items.InventoryCommands.MainClosed(c))
        {
            bool fetchedFood = fetch && Items.FeedSystem.IsFood(item);
            return bag is not null && bag.AddTo("backpack_content", item) || fetchedFood && inventory.AddTo("main", item);
        }

        if (bag is not null && c.IsPlayer && world.TakeIntoBackpack && bag.AddTo("backpack_content", item)) return true;
        return inventory.Add(item);
    }

    /// <summary>
    /// The stolen mark of a loose item of another faction (<see cref="GroundItem.OwnedBy"/>): the mark it carries when that names the owner (a
    /// stolen item dropped again), a slot's item its building's owner (<see cref="Crime.CrimeSystem.OwnerMark"/>), else the owner faction alone.
    /// </summary>
    static StolenMark OwnerMark(World world, GroundItem item)
    {
        if (item.Item.Mark.Faction == item.OwnedBy) return item.Item.Mark;

        if (ItemSlots.BuildingOf(item.Slot) is { } building)
            return Crime.CrimeSystem.OwnerMark(world, building, item.OwnedBy);

        return StolenMark.OfFaction(item.OwnedBy);
    }

    /// <summary>
    /// An animal's pick-up of a limb: into its mouth when it has the point, else nothing (no sound or message, the limb stays where it lies); a limb
    /// 259 <paramref name="fetch"/>ed for an animal that <see cref="Items.FeedSystem.EatsLimbs"/> is eaten there (Meitou).
    /// </summary>
    static void TakeInMouth(World world, int slot, CharacterCold cold, Items.GroundItem item, bool fetch)
    {
        if (!Items.FeedSystem.HasMouth(cold))
        {
            if (fetch && Items.FeedSystem.EatsLimbs(world, cold)) Items.FeedSystem.EatOffGround(world, slot, cold, item);
            return;
        }

        world.GroundItems.Take(item.Id);
        Items.FeedSystem.HoldInMouth(world, slot, cold, item.Item, item.Fall?.SkinTone ?? default);
        world.EmitSound(SoundKind.PickedUp, slot, world.Characters.Next[slot].Position);
    }

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);
}
