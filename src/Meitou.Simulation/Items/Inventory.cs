using System.Collections.Concurrent;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Items;

/// <summary>
/// A character's inventory: its items in sections, with their grid cells. The main section is a grid of <see cref="MainWidth"/> x
/// <see cref="MainHeight"/> cells (the size observed in the vanilla inventory screenshot, docs/game/ui-screens.md); a backpack's contents are an
/// inventory of the CONTAINER's storage size. Only serial phases change it.
/// </summary>
public sealed class Inventory(int width, int height)
{
    /// <summary>
    /// The main grid's size in cells.
    /// </summary>
    public const int MainWidth = 8, MainHeight = 10;

    /// <summary>
    /// A character's inventory with the main grid's size.
    /// </summary>
    public Inventory() : this(MainWidth, MainHeight) { }

    /// <summary>
    /// The width of the grid in cells.
    /// </summary>
    public int Width { get; } = width;
    /// <summary>
    /// The height of the grid in cells.
    /// </summary>
    public int Height { get; private set; } = height;

    /// <summary>
    /// Adds <paramref name="rows"/> rows to the bottom of the grid (the trader window's stock section grows on demand,
    /// <c>ShopTraderInventorySection::addItem</c> <c>FUN_140954ba0</c>).
    /// </summary>
    internal void Grow(int rows)
    {
        if (rows > 0) Height += rows;
    }
    /// <summary>
    /// The items, each with its section and cell.
    /// </summary>
    public List<ItemInstance> Items { get; } = [];

    /// <summary>
    /// The worn backpack, if any.
    /// </summary>
    public ItemInstance? Backpack => Items.Find(i => i.Section == "backpack_attach");

    /// <summary>
    /// The weight of everything in this inventory (not including a carried person or fitted prosthetics, which vanilla keeps outside the inventory).
    /// With <paramref name="skipDeath"/> the death items (<see cref="ItemInstance.Death"/>) weigh nothing: a living owner's do not count in the
    /// original's Total Weight (<b>Observed</b>, docs/game/animals.md "Death items").
    /// </summary>
    public float ContentWeight(bool skipDeath = false)
    {
        float w = 0;
        foreach (var i in Items)
            if (!InventoryCommands.IsLimbSection(i.Section) && !(skipDeath && i.Death)) w += i.WeightOf(skipDeath);

        return w;
    }

    /// <summary>
    /// <see cref="ContentWeight(bool)"/> with the item on the mouse when it was lifted from this inventory: the original keeps counting a held item in
    /// the section it came from (<c>FUN_140749160</c>), times the worn bag's factor when that is the bag's contents.
    /// </summary>
    public float ContentWeight(HeldItem? held, bool skipDeath = false) => ContentWeight(skipDeath) + HeldWeight(held, skipDeath);

    /// <summary>
    /// What <paramref name="held"/> adds to <see cref="ContentWeight(bool)"/>: its weight (times the worn bag's factor when it came out of the bag's
    /// contents) when it was lifted from this inventory, else nothing.
    /// </summary>
    public float HeldWeight(HeldItem? held, bool skipDeath = false)
    {
        if (held is null || held.Grid != this || InventoryCommands.IsLimbSection(held.Section) || skipDeath && held.Item.Death) return 0;

        float factor = held.Section == "backpack_content" ? Backpack?.ContentsFactor ?? 1 : 1;
        return held.Item.WeightOf(skipDeath) * factor;
    }

    /// <summary>
    /// First cell where a w x h footprint fits among the items of <paramref name="section"/>, row by row from the top, left to right, or false. A
    /// grid too large for <see cref="FindMasked"/> (a trader's window) is walked cell by cell: one some item overlaps skips on past that item's
    /// right edge, as every cell before it overlaps the item too.
    /// </summary>
    public bool FindCell(string section, int w, int h, out int x, out int y)
    {
        if (Width is > 0 and <= 64 && Height is > 0 and <= MaskedRows && w > 0 && h > 0) return FindMasked(section, w, h, out x, out y);

        for (y = 0; y + h <= Height; y++)
        {
            for (x = 0; x + w <= Width;)
            {
                int blocked = BlockedTo(section, x, y, w, h);
                if (blocked < 0) return true;

                x = Math.Max(blocked, x + 1);
            }
        }

        x = y = 0;
        return false;
    }

    /// <summary>
    /// The most rows <see cref="FindMasked"/> keeps on the stack.
    /// </summary>
    const int MaskedRows = 128;

    /// <summary>
    /// <see cref="FindCell"/> over a bit per taken cell, one word per row, so a full storage refuses an item after one pass over its items: the
    /// storage searches ask every storage in range.
    /// </summary>
    bool FindMasked(string section, int w, int h, out int x, out int y)
    {
        Span<ulong> taken = stackalloc ulong[Height];
        taken.Clear();
        foreach (var i in Items)
        {
            if (i.Section != section) continue;

            int left = Math.Max(i.X, 0), right = Math.Min(i.X + i.Width, Width);
            if (left >= right) continue;

            ulong cells = ulong.MaxValue >> 64 - (right - left) << left;
            int end = Math.Min(i.Y + i.Height, Height);
            for (int row = Math.Max(i.Y, 0); row < end; row++) taken[row] |= cells;
        }

        for (y = 0; y + h <= Height; y++)
        {
            ulong used = 0;
            for (int row = y; row < y + h; row++) used |= taken[row];

            // A bit stays set where a run of free cells as long as the footprint starts.
            ulong free = ~used & ulong.MaxValue >> 64 - Width;
            for (int run = 1; run < w && free != 0;)
            {
                int step = Math.Min(run, w - run);
                free &= step < 64 ? free >> step : 0;
                run += step;
            }

            if (free == 0) continue;

            x = System.Numerics.BitOperations.TrailingZeroCount(free);
            return true;
        }

        x = y = 0;
        return false;
    }

    /// <summary>
    /// The right edge of the first item of <paramref name="section"/> a w x h footprint at (x, y) overlaps; -1 when it overlaps none.
    /// </summary>
    int BlockedTo(string section, int x, int y, int w, int h)
    {
        foreach (var i in Items)
        {
            if (i.Section != section) continue;
            if (x < i.X + i.Width && i.X < x + w && y < i.Y + i.Height && i.Y < y + h) return i.X + i.Width;
        }

        return -1;
    }

    /// <summary>
    /// Whether a w x h footprint at (x, y) of <paramref name="section"/> overlaps no item (the bounds are the caller's to check).
    /// </summary>
    public bool IsFree(string section, int x, int y, int w, int h)
    {
        foreach (var i in Items)
        {
            if (i.Section != section) continue;
            if ((long)x < (long)i.X + i.Width && (long)i.X < (long)x + w && (long)y < (long)i.Y + i.Height && (long)i.Y < (long)y + h) return false;
        }
        return true;
    }

    /// <summary>
    /// A backpack's contents: the CONTAINER's <c>stackable bonus minimum</c> and <c>stackable bonus mult</c> (1 and 1 for a character's own grid),
    /// see <see cref="LimitOf"/>.
    /// </summary>
    public int StackBonusMinimum { get; init; } = 1;
    /// <summary>
    /// A backpack's <c>stackable bonus mult</c> (1 for a character's own grid).
    /// </summary>
    public float StackBonusMult { get; init; } = 1;
    /// <summary>
    /// A storage limited to listed items (a resource store's <c>storage limit</c>): its stacks start from 1 instead of the record's <c>stackable</c>
    /// (<see cref="LimitOf"/>).
    /// </summary>
    public bool Limited { get; init; }

    /// <summary>
    /// How many units of <paramref name="item"/> one cell of this inventory holds (<c>FUN_1407466b0</c>, <b>Observed</b>): its
    /// <see cref="ItemInstance.StackLimit"/> (1 in a <see cref="Limited"/> storage), with this inventory's bonus applied
    /// (<see cref="ItemInfo.StackLimitIn"/>; a bag with mult 5 holds five of an item that does not stack elsewhere, <b>Observed</b>); 1 for the types
    /// that never stack (<see cref="InventoryCommands.NeverStacks"/>).
    /// </summary>
    public int LimitOf(ItemInstance item)
    {
        if (InventoryCommands.NeverStacks(item.Type)) return 1;
        int start = Limited ? 1 : item.StackLimit;
        if (StackBonusMinimum == 1 && StackBonusMult == 1) return Math.Max(start, 1);
        return ItemInfo.StackLimitIn(start, StackBonusMinimum, StackBonusMult);
    }

    /// <summary>
    /// A copy of this inventory and of every item in it (<see cref="ItemInstance.Copy"/>).
    /// </summary>
    public Inventory Copy()
    {
        var copy = new Inventory(Width, Height) { StackBonusMinimum = StackBonusMinimum, StackBonusMult = StackBonusMult, Limited = Limited };
        copy.Items.AddRange(Items.Select(i => i.Copy()));
        return copy;
    }

    /// <summary>
    /// Puts an item in, honouring the stack limit of each inventory (<see cref="LimitOf"/>): first it tops up stacks of the same record and quality
    /// in the main grid, then in the backpack; what is left takes the first free cells of <c>main</c>, then of the backpack, at most a full stack per
    /// cell (the item itself goes into the last cell, split-off copies into the others). True when every unit found a place; otherwise what did not
    /// fit stays in <paramref name="item"/>'s <see cref="ItemInstance.Quantity"/> (the caller keeps or drops it) and the units placed stay placed.
    /// Units with a buy-back receipt top up any stack of their kind and their receipt joins it (<see cref="TradeReceipt.Join"/>), as the original's
    /// auto-add (<c>FUN_14074c8b0</c>) moves their buy-back count. <paramref name="mainShut"/>: the main grid takes nothing, only the backpack does
    /// (a live animal's, <see cref="InventoryCommands.MainClosed"/>). A container holding items never goes into the backpack (<see
    /// cref="InventoryCommands.FitsInBag"/>).
    /// </summary>
    public bool Add(ItemInstance item, bool mainShut = false)
    {
        var bag = InventoryCommands.FitsInBag(item, Backpack) ? Backpack?.Contents : null;
        if ((!mainShut && TopUp(this, item)) || (bag is not null && TopUp(bag, item))) return true;
        if (!mainShut && Place(this, "main", item)) return true;
        return bag is not null && Place(bag, "backpack_content", item);
    }

    /// <summary>
    /// Whether one unit of <paramref name="item"/> would find a place in <see cref="Add"/> (a dry run, nothing changes): a stack of it in the main
    /// grid or the backpack with room left, or a free cell in either. The state <c>gotInventoryRoomForResources</c> (82, <c>FUN_14059bd80</c>: the
    /// inventory, else the worn backpack's; never the backpack for a container holding items). <paramref name="mainShut"/>: the main grid takes
    /// nothing, only the backpack does, as in <see cref="Add"/>.
    /// </summary>
    public bool HasRoomFor(ItemInstance item, bool mainShut = false) => !mainShut && Room(this, "main", item)
        || InventoryCommands.FitsInBag(item, Backpack) && Backpack?.Contents is { } bag && Room(bag, "backpack_content", item);

    /// <summary>
    /// The signature before <c>mainShut</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public bool HasRoomFor(ItemInstance item) => HasRoomFor(item, false);

    /// <summary>
    /// Whether <paramref name="section"/> takes one unit of <paramref name="item"/> (a dry run): a stack of it with room left, or a free cell.
    /// </summary>
    public bool HasRoomIn(string section, ItemInstance item) => Room(this, section, item, ignoreDeath: false);

    /// <summary>
    /// <see cref="HasRoomIn(string, ItemInstance)"/> treating <paramref name="item"/> as non-death without mutating it (thread-safe for parallel AI).
    /// </summary>
    internal bool HasRoomIn(string section, ItemInstance item, bool ignoreDeath) => Room(this, section, item, ignoreDeath);

    /// <summary>
    /// Whether <paramref name="inv"/>'s <paramref name="section"/> takes one unit of <paramref name="item"/>: a stack of it with room left, or a
    /// free cell.
    /// </summary>
    static bool Room(Inventory inv, string section, ItemInstance item, bool ignoreDeath = false)
    {
        int limit = inv.LimitOf(item);
        if (limit > 1)
            foreach (var other in inv.Items)
                if (other.Section == section && SameStack(other, item, ignoreDeath) && other.Contents is null && other.Quantity < limit)
                    return true;
        return inv.FindCell(section, item.Width, item.Height, out _, out _);
    }

    /// <summary>
    /// Whether two items may share a stack: same record, company and material (as <see cref="InventoryCommands.Stackable"/>, <c>FUN_14075d510</c>),
    /// stolen mark (the original's owner hands, <c>FUN_14075d470</c>: goods stolen from two owners stay apart, and apart from clean ones, #1053),
    /// death flag, mod tag. The material keeps blueprints of different researches apart: they share their look record (#354). The unique flag is
    /// not compared (<c>FUN_14075d510</c> does not read <c>+0x12a</c>, <b>Verified</b> by decompile): a stack keeps its own flag, whatever joins it.
    /// </summary>
    internal static bool SameStack(ItemInstance a, ItemInstance b, bool ignoreDeath = false) => a.Record == b.Record && a.MaterialId == b.MaterialId
            && a.CompanyId == b.CompanyId && a.Tags == b.Tags && a.Mark == b.Mark
        && (ignoreDeath ? !a.Death : a.Death == b.Death);

    /// <summary>
    /// The original's auto-add into one section (<c>FUN_14074c8b0</c>): tops up the stacks of <paramref name="section"/> first, then takes the first
    /// free cells row by row from the top, left to right, a full stack per cell. True when every unit found a place; what did not fit stays in
    /// <paramref name="item"/>.
    /// </summary>
    public bool AddTo(string section, ItemInstance item) => TopUp(this, item, section) || Place(this, section, item);

    /// <summary>
    /// <see cref="AddTo"/>'s top-up alone: units of <paramref name="item"/> into the stacks of <paramref name="section"/> with room left; true when
    /// none are left.
    /// </summary>
    internal bool TopUpIn(string section, ItemInstance item) => TopUp(this, item, section);

    /// <summary>
    /// Moves units of <paramref name="item"/> into stacks of <paramref name="into"/> with room left (of <paramref name="section"/>, else of its
    /// grids), with their buy-back receipt (<see cref="InventoryCommands.Merge(ItemInstance, ItemInstance, int)"/>); true when none are left.
    /// </summary>
    static bool TopUp(Inventory into, ItemInstance item, string? section = null)
    {
        int limit = into.LimitOf(item);
        if (limit <= 1) return false;
        foreach (var other in into.Items)
        {
            if (ReferenceEquals(other, item) || !SameStack(other, item) || other.Contents is not null
                || (section is null ? other.Section is not ("main" or "backpack_content") : other.Section != section)) continue;
            int move = Math.Min(limit - other.Quantity, item.Quantity);
            if (move <= 0) continue;

            // The last units bring the stack's partly used one: its charges join the kept stack's instead of being dropped (#620).
            InventoryCommands.Merge(other, item, move);
            if (item.Quantity <= 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Puts the units of <paramref name="item"/> into free cells of <paramref name="into"/>, a full stack per cell; true when none are left.
    /// </summary>
    static bool Place(Inventory into, string section, ItemInstance item)
    {
        int limit = into.LimitOf(item);
        while (into.FindCell(section, item.Width, item.Height, out int x, out int y))
        {
            var unit = item.Quantity <= limit ? item : item.WithQuantity(limit);
            unit.Section = section;
            unit.X = x;
            unit.Y = y;
            into.Items.Add(unit);
            if (ReferenceEquals(unit, item)) return true;
            item.Quantity -= limit;
        }
        return false;
    }

    /// <summary>
    /// Whether any item in the traversal of <see cref="All"/> has this type, without creating an iterator per bag.
    /// </summary>
    internal bool ContainsType(FcsRecordType type)
    {
        foreach (var item in Items)
        {
            if (item.Type == type || item.Contents?.ContainsType(type) == true) return true;
        }

        return false;
    }

    /// <summary>
    /// Every item of this inventory and of the backpack, in order.
    /// </summary>
    public IEnumerable<ItemInstance> All()
    {
        foreach (var i in Items)
        {
            yield return i;
            if (i.Contents is { } bag)
                foreach (var inner in bag.All()) yield return inner;
        }
    }

    /// <summary>
    /// The items a search of the carrier finds: this inventory's own and the worn backpack's contents, with <paramref name="carriedBags"/> also the
    /// contents of bags carried in the grid (<see cref="All"/>; the game's searches miss those, Meitou fix <see cref="World.BagSearchFix"/>).
    /// </summary>
    public IEnumerable<ItemInstance> Searched(bool carriedBags) => carriedBags ? All() : Items.Concat(Backpack?.Contents?.All() ?? []);

    /// <summary>
    /// The bags carried in the grid (containers other than the worn backpack).
    /// </summary>
    public IEnumerable<Inventory> CarriedBags()
    {
        var worn = Backpack;
        foreach (var i in Items)
            if (i.Contents is { } bag && !ReferenceEquals(i, worn)) yield return bag;
    }

    /// <summary>
    /// The items the windows list, each with its index in <see cref="All"/> (the number the drag tokens carry): this inventory's own and the worn
    /// backpack's own items. The contents of a container carried in the grid or in the worn bag are not listed (their cells would draw over the bag's
    /// in its window; the original opens only the worn backpack's grid).
    /// </summary>
    public IEnumerable<(int Index, ItemInstance Item)> Shown()
    {
        int index = 0;
        var worn = Backpack;
        foreach (var i in Items)
        {
            yield return (index++, i);
            if (i.Contents is not { } bag) continue;

            bool open = ReferenceEquals(i, worn);
            foreach (var inner in bag.All())
            {
                if (open && bag.Items.Contains(inner)) yield return (index, inner);
                index++;
            }
        }
    }

    /// <summary>
    /// Removes one unit of an item (the whole item when it is the last), wherever it is.
    /// </summary>
    public bool RemoveOne(ItemInstance item)
    {
        if (Items.Contains(item))
        {
            if (item.Quantity > 1) item.Quantity--;
            else Items.Remove(item);
            return true;
        }
        foreach (var i in Items)
            if (i.Contents is { } bag && bag.RemoveOne(item)) return true;
        return false;
    }

    /// <summary>
    /// Removes an item whole (every unit of its stack), wherever it is (this inventory or the backpack).
    /// </summary>
    public bool Remove(ItemInstance item)
    {
        if (Items.Remove(item)) return true;
        foreach (var i in Items)
            if (i.Contents is { } bag && bag.Remove(item)) return true;
        return false;
    }

    /// <summary>
    /// Adds the items (record, place, quantity, level, quality, charges, the unique and rotated flags, a mod tag, buy-back coins, a bag's contents) to
    /// the world hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Items.Count);
        foreach (var i in Items)
        {
            h.Add(Rng.StableHash(i.Record));
            h.Add(Rng.StableHash(i.Section));
            h.Add(i.X);
            h.Add(i.Y);
            h.Add(i.Quantity);
            h.Add(i.Level);
            h.Add(i.Quality);
            h.Add(i.Charges);
            if (i.Unique) h.Add(Rng.StableHash("Unique"));
            if (i.Rotated) h.Add(Rng.StableHash("Rotated"));
            if (i.Tags.Length > 0) HashTag(ref h, i.Tags);   // only when tagged, so untagged inventories hash as before
            if (i.Buyback is { } receipt)
            {
                h.Add(Rng.StableHash("Buyback"));
                h.Add(receipt.Sell);
                h.Add(receipt.Coins.Length);
                foreach (long coins in receipt.Coins) h.Add(coins);
            }
            i.Contents?.Hash(ref h);
        }
    }

    /// <summary>
    /// Adds a code mod's item tag (<see cref="ItemInstance.ModTag"/>) to the world hash after a field marker.
    /// </summary>
    internal static void HashTag(ref StateHasher h, string tag)
    {
        h.Add(Rng.StableHash("ModTag"));
        h.Add(Rng.StableHash(tag));
    }
}
