using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Items;

/// <summary>
/// Open a container (<see cref="Locks.Fixture.Id"/>): the nearest of the characters (the selection when empty) who may walks to it and its window
/// opens. A locked one not the player's: with <paramref name="Alt"/> its lock is picked (76 PICK_LOCK), else the hint and a walk to it; another
/// faction's BF_SHOP one without Alt: the steal hint and a walk. A machine's site id (a storage, a rock's output, a bench, a town's machine) opens
/// its inventory the same way (the original's Inventory verb, order 26).
/// </summary>
public sealed record OpenContainerOrder(IReadOnlyList<CharacterId> Characters, string Fixture, bool Alt = false) : OrderCommand;

/// <summary>
/// Closes the open container's window.
/// </summary>
public sealed record CloseContainer : SimCommand;

/// <summary>
/// Opening a container of a building's interior (docs/game/locks.md "Containers"): a character walks up to it, its inventory shows in a window
/// beside the character's, and items are moved with <see cref="Production.PutInMachine"/> / <see cref="Production.TakeFromMachine"/> addressed by
/// the fixture id. <b>Engine choices</b>: the reach, a locked one refusing. A shop's stock container takes what is put in as any other (<see cref="Takes"/>); taking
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
    /// How far a container that stands on other furniture, a safe on a storage chest, may be above the floor it is worked from
    /// (<see cref="SameFloor"/>, #4383). Engine choice: more than a chest's height.
    /// </summary>
    internal const float StackedHeight = 45;

    /// <summary>
    /// How far (X/Z) a character may be from a container it puts into or takes from: the original's limit for an item moved out of a character's
    /// inventory (60; out of a building's, its bounds radius + 40, which a chest's is close to; docs/game/economy.md "Trading range").
    /// </summary>
    public const float TradingRange = 60;

    /// <summary>
    /// An <see cref="OpenContainerOrder"/> of <paramref name="seat"/>: the nearest character who may goes to the container with an order
    /// <paramref name="owner"/> gives; to another's locked one every character who may (<see cref="PickContainerInput"/>).
    /// </summary>
    internal static void OpenContainerInput(World world, PlayerSeat seat, Items.OpenContainerOrder order, IOrderOwner owner)
    {
        if (GroundBags.Find(world, order.Fixture) is not { } fixture)
        {
            OpenMachineInput(world, seat, order, owner);
            return;
        }

        bool own = fixture.Owner == seat.Faction.Index;
        bool theirs = fixture.Owner >= 0 && !own;
        bool locked = fixture.Lock is { EffectivelyLocked: true };

        // A locked container not the player's, an unowned one too, is picked (76) with Alt (the original's FUN_1407fc6e0 tests only the player's
        // ownership, FUN_140546dd0); the rest is 26 Loot (the original's container order), or a 29 walk to it.
        if (locked && !own)
        {
            PickContainerInput(world, seat, order, owner, fixture);
            return;
        }

        var row = Meitou.Data.Gameplay.Ai.TaskType.LootTarget;
        int best = PlayerOrders.NearestTaker(world, order, order.Characters, row, fixture.Position, NoInventory);
        if (best < 0) return;
        InventoryPause.Told(world, best);
        if (locked)
        {
            world.Post(seat.Faction, Locks.LockSystem.Line(world, world.Characters.Cold(best)!, "It's locked."));
            return;
        }
        if (fixture.Function == Meitou.Data.World.TownBuildings.ShopFunction && !order.Alt && theirs)
        {
            // Another faction's BF_SHOP container (9) without Alt: the original's hint and a move (FUN_1407fc6e0); with Alt (the menu's Loot) the
            // walker steals from it. Its other containers, a shop's stock ones too, open without Alt (#784).
            world.Post(seat.Faction, "Hold down the ALT key to steal items");
            PlayerOrders.Give(world, best, ContainerOrder(world, seat, owner, row, fixture, walkOnly: true), order.Queued);
            return;
        }
        PlayerOrders.Give(world, best, ContainerOrder(world, seat, owner, row, fixture, walkOnly: false), order.Queued);
    }

    /// <summary>
    /// An <see cref="OpenContainerOrder"/> on another's locked container: with Alt every character who may picks its lock (76), each adding its time to
    /// the lock's, else the hint and a walk of them all to it, as the original's dispatch gives both to the whole selection (<c>FUN_1407fc6e0</c> ->
    /// <c>FUN_1407fa650</c> / <c>FUN_1407fa850</c> -> <c>FUN_1407f9e20</c>, <b>Verified</b>; docs/game/locks.md "Player orders on locks").
    /// </summary>
    static void PickContainerInput(World world, PlayerSeat seat, Items.OpenContainerOrder order, IOrderOwner owner, Locks.Fixture fixture)
    {
        var row = order.Alt ? Meitou.Data.Gameplay.Ai.TaskType.PickLock : Meitou.Data.Gameplay.Ai.TaskType.LootTarget;
        var takers = PlayerOrders.Takers(world, order, order.Characters, row, NoInventory);
        if (takers.Count == 0) return;

        if (!order.Alt) world.Post(seat.Faction, "Hold down the ALT key to pick the lock.");
        foreach (int s in takers)
        {
            InventoryPause.Told(world, s);
            PlayerOrders.Give(world, s, ContainerOrder(world, seat, owner, row, fixture, walkOnly: !order.Alt), order.Queued);
        }
    }

    /// <summary>
    /// An <see cref="OpenContainerOrder"/> on a machine (a storage, a rock's output, a bench, a town's machine): the nearest character who may goes
    /// to it with the loot order (26), as to a container, and stands there while its window is open (<see cref="Holds"/>). The original's Inventory
    /// (or Loot) verb of a building with an inventory is that order (<c>FUN_1407a6bc0</c>), whose task lasts until the window closes
    /// (docs/game/carry-loot.md "Loot order window").
    /// </summary>
    static void OpenMachineInput(World world, PlayerSeat seat, Items.OpenContainerOrder order, IOrderOwner owner)
    {
        if (world.SystemOf<Production.ProductionSystem>()?.OrderedMachineSite(world, order.Fixture) is not { } site) return;
        if (world.Players.InnRentals.IsBlockedFor(site.Id, seat.Faction.Index))
        {
            world.Post(seat.Faction, Loc.Tr("That storage is rented to another faction."));
            return;
        }

        var row = Meitou.Data.Gameplay.Ai.TaskType.LootTarget;
        int best = PlayerOrders.NearestTaker(world, order, order.Characters, row, site.Position, NoInventory);
        if (best < 0) return;

        InventoryPause.Told(world, best);
        PlayerOrders.Give(world, best, new OrderEntry(row, owner) { Site = site.Id, Point = site.Position, Seat = seat.Id }, order.Queued);
    }

    /// <summary>
    /// The order to open (26) or pick (76) a container, given by <paramref name="owner"/> for <paramref name="seat"/>; or only to walk to it
    /// (<paramref name="walkOnly"/>): a 29 move there (the original's walk without Alt, made at the zero point, <c>FUN_1407fc6e0</c>).
    /// </summary>
    static OrderEntry ContainerOrder(World world, PlayerSeat seat, IOrderOwner owner, Meitou.Data.Gameplay.Ai.TaskType row, Locks.Fixture fixture,
        bool walkOnly) =>
        walkOnly && world.SystemOf<MovementSystem>() is { } movement
            ? new(Meitou.Data.Gameplay.Ai.TaskType.MoveCusOrdered, movement) { Point = fixture.Position }
            : new(row, owner) { Site = fixture.Id, Point = fixture.Position, Seat = seat.Id };

    /// <summary>
    /// The start of a container order: the walk to it, or, in reach on its floor, the opening where the character stands. A machine's walk goes
    /// where its operators walk (<see cref="Production.ProductionSystem.MachineGoal"/>), as its position can lie inside it; a container's to its
    /// walk spot (<see cref="Locks.FixtureRegistry.WalkSpot"/>).
    /// </summary>
    internal static void StartContainer(World world, int slot, OrderEntry order)
    {
        var at = world.Characters.Next[slot].Position;
        bool walk = order.Row != Meitou.Data.Gameplay.Ai.TaskType.LootTarget
            || !InReach(world, slot, order.Site, at, order.Point);
        var goal = !walk ? null
                : IsMachine(world, order.Site) ? world.SystemOf<Production.ProductionSystem>()?.MachineGoal(world, order.Site, at)
                : WalkSpot(world, order.Site, at);
        var request = new TaskRequest(CharacterTask.GoTo, order.Row, TaskSource.Order) { Site = order.Site, Point = goal ?? order.Point,
                Detail = order.Detail };
        TaskStart.Start(world, slot, walk ? request : request with { Task = CharacterTask.Idle });

        // In reach the window opens at once, so also while paused (the order applies between ticks), as the original's loot task start opens it.
        if (!walk && WalkerSeat(world, slot) is { OpeningContainer: { } wanted } seat && wanted == order.Site)
            Open(world, seat, slot, wanted);
    }

    /// <summary>
    /// Each tick, for every seat: the walker in reach opens its container or machine; one given another order, downed or gone gives up. An open
    /// window stays until the player closes it; it closes when its opener is down or gone.
    /// </summary>
    internal static void ContainerWorkers(World world)
    {
        foreach (var seat in world.Players.Seats)
        {
            WalkToContainer(world, seat);
            KeepOpenContainer(world, seat);
        }
    }

    /// <summary>
    /// The walk of <paramref name="seat"/>'s walker to the container it opens: in reach the window opens; the walker given another order, downed,
    /// carried or gone, or walking elsewhere, gives up.
    /// </summary>
    static void WalkToContainer(World world, PlayerSeat seat)
    {
        if (seat.OpeningContainer is not { } wanted) return;

        if (world.Players.InnRentals.IsBlockedFor(wanted, seat.Faction.Index))
        {
            seat.OpeningContainer = null;
            return;
        }

        var table = world.Characters;
        if (PlaceOf(world, wanted) is not { } place || !table.TryResolveNext(seat.ContainerWalker, out int s)
                || table.Cold(s) is not { Medical.Incapacitated: false } || !table.Cold(s)!.CarriedBy.IsNone)
            seat.OpeningContainer = null;
        else if (InReach(world, s, wanted, table.Next[s].Position, place))
        {
            if (Factions.ClanShield.ShieldsLoot(world, s, wanted))
            {
                seat.OpeningContainer = null;   // the order step says why
                return;
            }

            if (table.Next[s].Task == (byte)CharacterTask.GoTo || WalkEnded(table.Cold(s)!, wanted)) Arrive(table, s, wanted);
            Open(world, seat, s, wanted);
        }
        else if (table.Next[s].Task != (byte)CharacterTask.GoTo || !WalksTo(world, s, wanted, place))
            seat.OpeningContainer = null;
    }

    /// <summary>
    /// <paramref name="seat"/>'s open window stays until the player closes it; it closes when its opener is down or gone, and the opener's pause ends
    /// when combat breaks it.
    /// </summary>
    static void KeepOpenContainer(World world, PlayerSeat seat)
    {
        if (seat.OpenContainer is not { } open) return;

        // The original has no walk-away test: the windows stay until the player closes them (docs/game/locks.md "Containers"); only an opener
        // who is down or gone closes it here.
        var table = world.Characters;
        int o = -1;
        bool keep = !world.Players.InnRentals.IsBlockedFor(open, seat.Faction.Index) && PlaceOf(world, open) is not null
                && table.TryResolveNext(seat.ContainerOpener, out o)
                && table.Cold(o) is { Medical.Incapacitated: false };
        if (!keep) seat.OpenContainer = null;

        // Its opener's pause ends when combat breaks it; the window stays open, as the original's.
        else if (Holds(world, o, open) && InventoryPause.CombatEnds(world, o, table.Cold(o)!)) TaskStart.End(world, o, TaskEnd.Done);
    }

    /// <summary>
    /// The seat whose walker is the character in <paramref name="slot"/> (<see cref="PlayerSeat.ContainerWalker"/>) walking to open a container, or
    /// null for none.
    /// </summary>
    static PlayerSeat? WalkerSeat(World world, int slot)
    {
        var id = world.Characters.IdOf(slot);
        foreach (var seat in world.Players.Seats)
        {
            if (seat.OpeningContainer is not null && seat.ContainerWalker == id) return seat;
        }
        return null;
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> is walking to open a container for a seat (<see cref="PlayerSeat.OpeningContainer"/>).
    /// </summary>
    internal static bool Walks(World world, int slot) => WalkerSeat(world, slot) is not null;

    /// <summary>
    /// Whether the character in <paramref name="slot"/> holds a seat's open container (<see cref="Holds(World, int, string)"/>).
    /// </summary>
    internal static bool HoldsAny(World world, int slot)
    {
        foreach (var seat in world.Players.Seats)
        {
            if (seat.OpenContainer is { } open && Holds(world, slot, open)) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> is the opener of a seat's open container <paramref name="id"/>.
    /// </summary>
    static bool OpensContainer(World world, int slot, string id)
    {
        var opener = world.Characters.IdOf(slot);
        foreach (var seat in world.Players.Seats)
        {
            if (seat.OpenContainer == id && seat.ContainerOpener == opener) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> at <paramref name="at"/> reaches container <paramref name="site"/> at <paramref name="point"/>:
    /// on its floor, within <see cref="ContainerReach"/> of its position or in use range of its use node (<see cref="AtUseNode"/>), or where the mod
    /// that has it lets it reach (<see cref="IContainerSource.Reaches"/>); a machine where its operators reach it
    /// (<see cref="Production.ProductionSystem.AtInventory"/>, the original's <c>isAtLocation</c> at a building).
    /// </summary>
    static bool InReach(World world, int slot, string? site, Vector3 at, Vector3 point)
    {
        if (IsMachine(world, site)) return world.SystemOf<Production.ProductionSystem>()?.AtInventory(world, world.Characters.Next[slot], site) == true;
        if (site is not null && ContainerSources.Reaches(world, slot, site)) return true;
        if (!(GroundBags.Find(world, site) is { } box ? SameFloor(world, box, at) : Level(at, point))) return false;

        float gap = Vector2.Distance(Flat(at), Flat(point));
        return gap <= ContainerReach || gap <= TradingRange && AtUseNode(world, site, world.Characters.Next[slot]);
    }

    /// <summary>
    /// Whether the character <paramref name="n"/>, in the room of container <paramref name="site"/>
    /// (<see cref="Locks.FixtureRegistry.InStoreRoom"/>; outdoors for one outdoors), is in its use range of its use node nearest the character, or of
    /// its position without one, doubled once it has stopped, as at a machine: the original's <c>AI::isWithinChoppingRange</c> measures to <c>getPositionMarker</c>, whatever stands on the node
    /// (docs/game/buildings-production.md "Work distance"). A basket with other furniture over all its nodes is opened from beside that furniture
    /// (#4406).
    /// </summary>
    internal static bool AtUseNode(World world, string? site, in CharacterHot n)
    {
        if (site is null || world.Fixtures.Find(site) is not { } box || world.SystemOf<Population.PopulationSystem>()?.Data is not { } data)
            return false;
        var marker = Locks.FixtureRegistry.NodeNear(data.Db, box, n.Position, static node => node) ?? box.Position;

        return Construction.SiteReach.Within(n, Vector2.Distance(Flat(n.Position), Flat(marker)), MathF.Max(box.UseRange, ContainerReach))
            && Locks.FixtureRegistry.InStoreRoom(world, box, n.Position)
            && (world.Sight.BuildingOfFixture(world, box) is not null || world.Sight.OnFloorOf(world, box, n.Position));
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies within <see cref="ContainerReach"/> of the container's walk spot nearest it, inside its room
    /// (<see cref="Locks.FixtureRegistry.InStoreRoom"/>). A large storage's nodes lie 22 to 30 from its position (#2912).
    /// </summary>
    static bool AtWalkSpot(World world, string? site, Vector3 at) =>
        WalkSpot(world, site, at) is { } spot && world.Fixtures.Find(site!) is { } box && Locks.FixtureRegistry.InStoreRoom(world, box, at)
            && Vector2.Distance(Flat(at), Flat(spot)) <= ContainerReach;

    /// <summary>
    /// Where a walk to the container <paramref name="site"/> ends (<see cref="Locks.FixtureRegistry.WalkSpot"/>); null for a ground bag or without
    /// data.
    /// </summary>
    internal static Vector3? WalkSpot(World world, string? site, Vector3 from) =>
        site is not null && world.SystemOf<Population.PopulationSystem>()?.Data is { } data
            ? Locks.FixtureRegistry.WalkSpot(world, data.Db, site, from)
            : null;

    /// <summary>
    /// Whether <paramref name="id"/> names a machine (<see cref="OpenMachineInput"/>), not a container (<see cref="GroundBags.Find"/>).
    /// </summary>
    static bool IsMachine(World world, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id) =>
        id is not null && GroundBags.Find(world, id) is null && world.Machines.Find(id) is not null;

    /// <summary>
    /// Where the container or machine <paramref name="id"/> stands; null once it is gone.
    /// </summary>
    internal static Vector3? PlaceOf(World world, string id) =>
        GroundBags.Find(world, id)?.Position ?? world.SystemOf<Production.ProductionSystem>()?.MachineSite(world, id)?.Position;

    /// <summary>
    /// Whether the walker in <paramref name="slot"/> still walks to <paramref name="id"/> at <paramref name="place"/>: to a container, its walk's goal
    /// within <see cref="ContainerReach"/> of it or of its walk spot (<see cref="AtWalkSpot"/>); to a machine, on the order to it (its walk ends
    /// where its operators stand, which can lie farther).
    /// </summary>
    static bool WalksTo(World world, int slot, string id, Vector3 place)
    {
        var goal = world.Characters.Next[slot].Goal;
        if (!IsMachine(world, id)) return Vector2.Distance(goal, Flat(place)) <= ContainerReach || AtWalkSpot(world, id, new(goal.X, place.Y, goal.Y));

        return OnOrder(world.Characters.Cold(slot)!, id);
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> still stands at the open container <paramref name="id"/> on the order that opened it (row 26
    /// in place): its pause (<see cref="InventoryPause"/>), which the order holds until the window closes.
    /// </summary>
    internal static bool Holds(World world, int slot, string id) =>
        OpensContainer(world, slot, id)
        && world.Characters.Next[slot].Task == (byte)CharacterTask.Idle
        && OnOrder(world.Characters.Cold(slot)!, id);

    /// <summary>
    /// Whether the character's task is the player's loot order (26) on container or machine <paramref name="id"/>, walking there or at it.
    /// </summary>
    static bool OnOrder(CharacterCold cold, string id) =>
        cold.Running is { Row: Meitou.Data.Gameplay.Ai.TaskType.LootTarget, Source: TaskSource.Order } run && run.Site == id;

    /// <summary>
    /// Whether the order's walk to <paramref name="id"/> has ended this tick (its task still the walk, the character standing): the move step ends a
    /// walk before this serial step, and a machine can be reached only once its walker stops (a small rock's walk end), so the arrival still makes
    /// it the work in place before the order's next check would drop it as over.
    /// </summary>
    static bool WalkEnded(CharacterCold cold, string id) => OnOrder(cold, id) && cold.Running is { Task: CharacterTask.GoTo };

    /// <summary>
    /// The walker in <paramref name="slot"/> stops at container <paramref name="id"/>: its order's walk becomes the work in place
    /// (<see cref="CharacterTask.Idle"/>), as an opening in reach starts it (<see cref="StartContainer"/>), so the order runs on while the window
    /// is open (<see cref="Holds"/>).
    /// </summary>
    static void Arrive(CharacterTable table, int slot, string id)
    {
        var cold = table.Cold(slot)!;

        if (WalkEnded(cold, id)) cold.Running = cold.Running! with { Task = CharacterTask.Idle };

        TaskStart.Stand(table, slot);
    }

    /// <summary>
    /// The window of container <paramref name="id"/> opens for <paramref name="seat"/>, for its walker in <paramref name="slot"/>; a town
    /// container's opening starts its building's refill clock under the server's loot respawn (<see cref="Trading.HomeRefill"/>).
    /// </summary>
    static void Open(World world, PlayerSeat seat, int slot, string id)
    {
        (seat.OpenContainer, seat.ContainerOpener, seat.OpeningContainer) = (id, seat.ContainerWalker, null);
        seat.ContainerOpenings++;
        if (GroundBags.Find(world, id) is { } opened) world.HomeRefill.Opened(world, opened);
        world.EmitSound(SoundKind.Inspected, slot, world.Characters.Next[slot].Position);
        InventoryPause.Focus(world, seat, slot);
    }

    /// <summary>
    /// The one way to ask whether a character at <paramref name="at"/> is on the floor of container <paramref name="box"/>, for opening it and for
    /// working its lock (<c>LockSystem.AtWorkSpot</c>); never compare the two heights directly. Within <see cref="ContainerFloorSlack"/> of its
    /// origin, or up to <see cref="StackedHeight"/> under it in its building and on its floor number
    /// (<see cref="Perception.SightMap.OnFloorOf"/>), so nobody reaches one on the level above, which can be as little as 38 up (#1729). The original
    /// asks the floor number alone, whatever the height (<c>AI::isWithinChoppingRange</c> <c>FUN_14059c6d0</c>, <b>Verified</b>); the height limits
    /// are an engine choice.
    /// </summary>
    internal static bool SameFloor(World world, Locks.Fixture box, Vector3 at)
    {
        if (Level(at, box.Position)) return true;
        if (GroundBags.IsKey(box.Id)) return false;

        return box.Position.Y - at.Y is > 0 and <= StackedHeight && world.Sight.OnFloorOf(world, box, at);
    }

    /// <summary>
    /// Whether two points are within <see cref="ContainerFloorSlack"/> of each other in height.
    /// </summary>
    static bool Level(Vector3 a, Vector3 b) => MathF.Abs(a.Y - b.Y) <= ContainerFloorSlack;

    /// <summary>
    /// The container Take/Put address by <paramref name="site"/> (a fixture id) and the character, when it is open and the character is in reach
    /// (<see cref="InTradingRange"/>, which posts why not otherwise). Null when <paramref name="site"/> is not a container. Any character with
    /// an inventory: <c>Task_Loot_Order</c>'s start queues the window for whoever runs it, with no faction test (<c>FUN_140354dc0</c> →
    /// <c>FUN_140791830</c> kind 3, <b>Verified</b>), so an NPC opener's window moves items too.
    /// Nor is a knocked-out, imprisoned or carried one refused: the original's reach test asks for places, floors, cages and
    /// enemies only (<c>FUN_14070d290</c>, <b>Verified</b>), so one on a friend's shoulder takes from what the friend opened,
    /// on the friend's floor.
    /// </summary>
    internal static Locks.Fixture? ContainerFor(World world, string site, CharacterId who, out CharacterCold? cold)
    {
        cold = null;
        if (GroundBags.Find(world, site) is not { } f) return null;
        var table = world.Characters;
        if (!table.TryResolveNext(who, out int slot) || table.Cold(slot) is not { Inventory: not null } c)
            return f;
        var standing = table.Next[table.TryResolveNext(c.CarriedBy, out int carrier) ? carrier : slot].Position;
        if (f.Lock is { EffectivelyLocked: true }
            || !GroundBags.IsKey(site) && !ContainerSources.Reaches(world, slot, site) && !SameFloor(world, f, standing))
            return f;
        if (!InTradingRange(world, slot, site, f.Position)) return f;

        cold = c;
        return f;
    }

    /// <summary>
    /// The one way to ask whether a container's grid takes an item, whoever puts it in: the section's own test of the original
    /// (<c>FUN_14074bc30</c>, <b>Verified</b>), so a town's storage for one item takes only that one, as a player's
    /// (<see cref="Data.Gameplay.Construction.MachineData.TakesByHand(Data.GameDatabase, Data.Fcs.GameRecord, string, Data.Fcs.FcsRecordType)"/>).
    /// Never add to a building container's grid without it. True for a container whose record the data does not have.
    /// </summary>
    internal static bool Takes(Data.GameDatabase? db, Locks.Fixture container, ItemInstance item) =>
        InventoryCommands.KeptIn(container.RecordId, item)
        && (db?.Find(container.RecordId) is not { } record || Data.Gameplay.Construction.MachineData.TakesByHand(db, record, item.Record, item.Type));

    /// <summary>
    /// <see cref="Takes(Data.GameDatabase, Locks.Fixture, ItemInstance)"/> for the container the player names by <paramref name="site"/>: true for
    /// one a mod has, whose own rule decides (<see cref="IContainerSource.Refuses"/>) but for where a mod keeps an item
    /// (<see cref="InventoryCommands.KeptIn"/>).
    /// </summary>
    internal static bool Takes(World world, Data.GameDatabase? db, string site, Locks.Fixture container, ItemInstance item) =>
        ContainerSources.Find(world, site) is not null ? InventoryCommands.KeptIn(container.RecordId, item) : Takes(db, container, item);

    /// <summary>
    /// Whether the character in <paramref name="slot"/> moves items in and out of container <paramref name="site"/> at <paramref name="point"/> from
    /// where it stands: within <see cref="TradingRange"/> of it, or where the mod that has it lets it reach
    /// (<see cref="IContainerSource.Reaches"/>); posts "Out of trading range." otherwise.
    /// </summary>
    internal static bool InTradingRange(World world, int slot, string site, Vector3 point)
    {
        if (Vector2.Distance(Flat(world.Characters.Next[slot].Position), Flat(point)) <= TradingRange) return true;
        if (ContainerSources.Reaches(world, slot, site)) return true;

        world.PostAbout(world.Characters.Cold(slot), "Out of trading range.");
        return false;
    }

    /// <summary>
    /// Whether <paramref name="c"/> has no inventory to take things into, so it is not sent to a container.
    /// </summary>
    static bool NoInventory(CharacterCold c) => c.Inventory is null;

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);
}
