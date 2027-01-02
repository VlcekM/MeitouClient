using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// Sends characters (the selection when empty) to work a complete player building: operate a well, harvest a farm, research at a bench; on a storage,
/// one haul trip there.
/// </summary>
public sealed record OperateOrder(IReadOnlyList<CharacterId> Characters, string Site) : OrderCommand;

/// <summary>
/// Gives characters (the selection when empty) the job an order of <paramref name="Type"/> on a player building becomes, at the end of their job
/// lists (the original's Shift with an order; <see cref="PermaJobs.Add"/>). A job type a code mod offers on buildings is given by its offer
/// (<see cref="ModJobOffer"/>, <see cref="PermaJobs.GiveOffered"/>).
/// </summary>
public sealed record AddJob(IReadOnlyList<CharacterId> Characters, Meitou.Data.Gameplay.Ai.TaskType Type, string Site) : SimCommand;

/// <summary>
/// Gives characters (the selection when empty) the job an order of <paramref name="Ordered"/> on a character becomes, untargeted, at the end of their
/// job lists (Shift with First Aid, Splint Injuries, an attack or a loot; <see cref="PermaJobs.Add"/>): 25 → 58 Medic (60 → 57 Robotics, which a
/// first aid on a robot <paramref name="Target"/> is), 249 → 250 Splint Rigging, 4 / 5 / 61 → 16 Attacking enemies, 26 → 238 Foraging animals.
/// </summary>
public sealed record AddOrderJob(IReadOnlyList<CharacterId> Characters, Meitou.Data.Gameplay.Ai.TaskType Ordered, CharacterId Target) : SimCommand;

/// <summary>
/// The original's order 146 USE_TURRET on a complete turret of the player's (function 12): the nearest of the characters (the selection when empty)
/// that can act operates it, standing at its gunner spot (<see cref="Ai.AiSystem.TurretSpot"/>); the combat system fires it (docs/simulation.md
/// "Production", "Combat").
/// </summary>
public sealed record UseTurretOrder(IReadOnlyList<CharacterId> Characters, string Site) : OrderCommand;

/// <summary>
/// The original's order 136 FEED_CORPSE_INTO_MACHINE without Shift (Corpse Disposal on a corpse machine): each character listed (the selection when
/// empty) gets order 136 on <see cref="Site"/> through its queue; one carrying a dead body takes it to that machine and feeds it in, one carrying
/// nothing is done at once.
/// </summary>
public sealed record DisposeCorpseOrder(IReadOnlyList<CharacterId> Characters, string Site) : OrderCommand;

/// <summary>
/// Takes the job at <paramref name="Index"/> off a character's job list (the list's X button).
/// </summary>
public sealed record RemoveJob(CharacterId Character, int Index) : SimCommand;

/// <summary>
/// Moves a character's job from <paramref name="From"/> to <paramref name="To"/> in its list (the list's rows are dragged to reorder, the original's
/// tutorial).
/// </summary>
public sealed record MoveJob(CharacterId Character, int From, int To) : SimCommand;

/// <summary>
/// Sets the per-job Haul to storage reach (<see cref="PermaJob.HaulReach"/>) of the job at <paramref name="Index"/> in
/// <paramref name="Character"/>'s list; null follows the faction's <see cref="PlayerFaction.HaulReach"/>. Engine setting, not in the original.
/// </summary>
public sealed record SetJobHaulReach(CharacterId Character, int Index, HaulReach? Reach) : SimCommand;

/// <summary>
/// A character puts an item of its own into a machine: <paramref name="Slot"/> k into recipe input k (as many units as the input still takes), -1
/// into the storage grid at (<paramref name="X"/>, <paramref name="Y"/>), or with X below 0 where it first fits (stacks of it first,
/// <see cref="Inventory.Add"/>). <paramref name="Count"/> above 0 moves at most that many units (a right click moves one), 0 the whole stack. The
/// character must stand within <see cref="ProductionSettings.TransferReach"/> of the building.
/// </summary>
public sealed record PutInMachine(CharacterId Character, InventoryItemToken Item, string Site, int Slot, int X = 0, int Y = 0,
    int Count = 0) : SimCommand;

/// <summary>
/// A character takes from a machine: <paramref name="Slot"/> -2 the output's items, k the items of input k, -1 the storage item at
/// <paramref name="Index"/>; into its inventory where they first fit (a storage item as the right click's move,
/// <see cref="InventoryCommands.MoveInto"/>: its open bag first with <see cref="BagFirst"/>). <paramref name="Count"/> above 0 takes at most that
/// many units, 0 all. Dragging goes through the held item (<see cref="LiftItem"/>).
/// </summary>
public sealed record TakeFromMachine(CharacterId Character, string Site, int Slot, int Index = 0, int Count = 0) : SimCommand
{
    /// <summary>
    /// A storage item goes into the character's open bag first (the right click's move).
    /// </summary>
    public bool BagFirst { get; init; }
}

/// <summary>
/// The ARRANGE button of a machine's storage window (a research bench's): its grid as <see cref="Items.InventoryCommands.Arrange(Items.Inventory)"/>.
/// </summary>
public sealed record ArrangeMachine(string Site) : SimCommand;

/// <summary>
/// Queues a research (paying its cost from the research benches when it was never paid).
/// </summary>
public sealed record QueueResearch(string Research) : SimCommand;

/// <summary>
/// Takes a research off the queue; its progress is kept for when it is queued again.
/// </summary>
public sealed record CancelResearch(string Research) : SimCommand;

/// <summary>
/// Moves a queued research to the position of another queued research.
/// </summary>
public sealed record MoveResearch(string Research, string Target) : SimCommand;

/// <summary>
/// Queues a craft at a crafting bench: an option's key (<see cref="Meitou.Data.Gameplay.Construction.CraftOption.Key"/>), <paramref name="Count"/>
/// times.
/// </summary>
public sealed record QueueCraft(string Site, string Option, int Count = 1) : SimCommand
{
    /// <summary>
    /// Queues one persistent bill for Count units.
    /// </summary>
    public Guid BillId { get; init; }

    /// <summary>
    /// Optional settings when pasting a bill. New bills start with the order's count.
    /// </summary>
    public CraftBillSettings? BillSettings { get; init; }

    /// <summary>
    /// The rows that fit in this queue. A persistent bill takes one row regardless of its quantity.
    /// </summary>
    internal int RowsToAdd(int queued)
    {
        int rows = BillId == Guid.Empty ? Math.Max(1, Count) : 1;
        return Math.Min(rows, ProductionSystem.MaxCraftQueue - queued);
    }

    /// <summary>
    /// Creates the one persistent bill for this order, or null for a legacy order of separate crafts.
    /// </summary>
    internal CraftBill? NewBill()
    {
        if (BillId == Guid.Empty) return null;

        var settings = BillSettings ?? new CraftBillSettings("", Math.Max(1, Count));
        return new(BillId, settings.Normalize());
    }
}

/// <summary>
/// Adjusts a bill's remaining count or stock target by identity.
/// </summary>
public sealed record AdjustCraftBill(string Site, Guid BillId, int Delta) : SimCommand
{
    /// <summary>
    /// Only the six steps offered by the quantity arrows are valid commands.
    /// </summary>
    internal bool HasValidDelta => Delta is -100 or -10 or -1 or 1 or 10 or 100;

    /// <summary>
    /// Bounds a quantity after a step, widening before addition so increases near the limit cannot wrap.
    /// </summary>
    internal static int AdjustQuantity(int value, int delta, int max = int.MaxValue) =>
        (int)Math.Clamp((long)value + delta, 0, max);
}

/// <summary>
/// Updates one saved bill's settings by identity.
/// </summary>
public sealed record EditCraftBill(string Site, Guid BillId, CraftBillSettings Settings) : SimCommand
{
    /// <summary>
    /// Keeps any production that completed after the editor's snapshot if the fixed quantity was untouched.
    /// </summary>
    public bool PreserveRemaining { get; init; }
}

/// <summary>
/// Takes the craft at <paramref name="Index"/> off a bench's queue (its progress is lost, as the original).
/// </summary>
public sealed record CancelCraft(string Site, int Index) : SimCommand
{
    /// <summary>
    /// The queue revision shown by a grouped row; null retains the original index-only cancellation contract.
    /// </summary>
    public long? ExpectedRevision { get; init; }

    /// <summary>
    /// The identity to remove for a bill, independent of its current row.
    /// </summary>
    public Guid BillId { get; init; }

    /// <summary>
    /// Resolves a bill by identity even after a reorder. An index-only cancellation needs the displayed revision, when supplied.
    /// </summary>
    internal int ResolveIndex(long revision, Func<Guid, int> findBill)
    {
        if (BillId != Guid.Empty) return findBill(BillId);
        if (ExpectedRevision is { } expected && expected != revision) return -1;

        return Index;
    }
}

/// <summary>
/// Moves the bench job at From to To if the queue still has the revision and recipe keys seen when the player took the row.
/// </summary>
public sealed record MoveCraft(string Site, int From, int To, IReadOnlyList<string> Expected) : SimCommand
{
    /// <summary>
    /// How many consecutive identical jobs to move together; one retains the original single-job contract. To names a target job:
    /// the block goes before it when moving up, after it when moving down.
    /// </summary>
    public int Count { get; init; } = 1;

    /// <summary>
    /// The queue revision at the press. Null keeps the recipe-only check for callers using the original command signature.
    /// </summary>
    public long? ExpectedRevision { get; init; }

    /// <summary>
    /// Where the group goes after removing it, or null for a stale queue, an invalid group or a drop onto itself.
    /// </summary>
    internal int? InsertionIndex(long revision, IReadOnlyList<string> keys)
    {
        if (ExpectedRevision is { } expected && expected != revision) return null;
        if ((uint)From >= (uint)keys.Count || (uint)To >= (uint)keys.Count) return null;
        if (Count <= 0 || Count > keys.Count - From) return null;
        if (To >= From && To < From + Count) return null;
        if (!keys.SequenceEqual(Expected)) return null;

        for (int i = From + 1; i < From + Count; i++)
        {
            if (keys[i] != keys[From]) return null;
        }

        return To < From ? To : To - Count + 1;
    }

    /// <summary>
    /// Moves a validated group in the job list or one of its matching lists in the client view.
    /// </summary>
    internal void MoveRows<T>(List<T> rows, int insert)
    {
        var moved = rows.GetRange(From, Count);
        rows.RemoveRange(From, Count);
        rows.InsertRange(insert, moved);
    }
}

/// <summary>
/// Sets a bench's repeat flag: a finished craft goes back to the end of the queue, a fixed bill at its full count.
/// </summary>
public sealed record RepeatCrafts(string Site, bool Repeat) : SimCommand;

/// <summary>
/// A machine's Power toggle (<c>power on</c>) or, for a consumer, its Battery toggle (<c>gets battery</c>); null leaves one as it is.
/// </summary>
public sealed record SetMachinePower(string Site, bool? PowerOn = null, bool? GetsBattery = null) : SimCommand;

/// <summary>
/// A storage's put or take priority, from its panel (<see cref="Machine.PutPriority"/>, <see cref="Machine.TakePriority"/>): applied to a complete
/// storage of the player's faction. Engine setting, not in the original.
/// </summary>
public sealed record SetStoragePriority(string Site, Items.StorageUse Use, Items.StoragePriority Level) : SimCommand;

/// <summary>
/// Whether a complete storage of the player's faction makes its inventory available to the player's owned shop (<see cref="Machine.ShopStock"/>).
/// Engine setting, not in the original.
/// </summary>
public sealed record SetStorageShopStock(string Site, bool ShopStock) : SimCommand;

/// <summary>
/// An item furnace's Active button: starts burning its grid, or stops it (<c>FurnaceBuilding::incinerate</c>).
/// </summary>
public sealed record IncinerateFurnace(string Site) : SimCommand;
