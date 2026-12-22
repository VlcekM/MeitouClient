using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Pure snapshot-level inventory grid operations shared by <see cref="InventoryEcho"/>: finding, removing, placing, swapping, combining,
/// auto-equipping, arranging, and validating slots against <see cref="GameDatabase"/> and <see cref="InventoryCommands"/> rules.
/// </summary>
static class InventoryGridHelper
{
    #region Lookup & Removal

    /// <summary>
    /// Outcome of placing an item at an explicit cell or slot (<see cref="PlaceAt"/>).
    /// </summary>
    /// <param name="Grid">The updated inventory view.</param>
    /// <param name="Placed">Number of units placed into the target.</param>
    /// <param name="Displaced">Item swapped out onto the cursor, or null.</param>
    /// <param name="Remainder">Leftover held units staying on the cursor after a stack limit cap, or null.</param>
    internal readonly record struct PlaceResult(InventoryView Grid, int Placed, InventoryItemView? Displaced, InventoryItemView? Remainder);

    /// <summary>
    /// Finds the item matching <paramref name="token"/> in <paramref name="view"/> (checking index first, then scanning by cell and identity).
    /// </summary>
    public static (int ListIndex, InventoryItemView Item)? FindItem(InventoryView view, InventoryItemToken token, bool checkSection = true)
    {
        int fallback = -1;
        for (int i = 0; i < view.Items.Count; i++)
        {
            var item = view.Items[i];
            if (item.Record != token.Record || (checkSection && item.Section != token.Section) || item.X != token.X || item.Y != token.Y
                || item.Quantity != token.Quantity || item.Quality != token.Quality)
            {
                continue;
            }

            if (item.Index == token.Index) return (i, item);
            if (fallback < 0) fallback = i;
        }

        return fallback >= 0 ? (fallback, view.Items[fallback]) : null;
    }

    /// <summary>
    /// Finds an item by its snapshot <see cref="InventoryItemView.Index"/> in <paramref name="view"/>.
    /// </summary>
    public static (int ListIndex, InventoryItemView Item)? FindByIndex(InventoryView view, int index)
    {
        for (int i = 0; i < view.Items.Count; i++)
        {
            if (view.Items[i].Index == index) return (i, view.Items[i]);
        }

        return null;
    }

    /// <summary>
    /// Finds the matching <see cref="TradeItemView"/> for <paramref name="token"/> in <paramref name="items"/>.
    /// </summary>
    public static (int ListIndex, TradeItemView Item)? FindTradeItem(IReadOnlyList<TradeItemView> items, InventoryItemToken token,
        bool checkSection = true)
    {
        int fallback = -1;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Record != token.Record || (checkSection && item.Section != token.Section) || item.X != token.X || item.Y != token.Y
                || item.Quantity != token.Quantity || item.Quality != token.Quality)
            {
                continue;
            }

            if (item.Index == token.Index) return (i, item);
            if (fallback < 0) fallback = i;
        }

        return fallback >= 0 ? (fallback, items[fallback]) : null;
    }

    /// <summary>
    /// Removes <paramref name="count"/> units (0 or &gt;= quantity: the whole stack) from item <paramref name="listIndex"/> of
    /// <paramref name="view"/>, shifting higher <see cref="InventoryItemView.Index"/> values down when the stack is removed.
    /// </summary>
    public static InventoryView RemoveUnits(InventoryView view, int listIndex, int count, out InventoryItemView taken)
    {
        var item = view.Items[listIndex];
        int n = count <= 0 || count >= item.Quantity ? item.Quantity : count;
        taken = item with { Quantity = n };

        var items = new List<InventoryItemView>(view.Items.Count);
        if (n >= item.Quantity)
        {
            for (int i = 0; i < view.Items.Count; i++)
            {
                if (i == listIndex) continue;

                var other = view.Items[i];
                items.Add(other.Index > item.Index ? other with { Index = other.Index - 1 } : other);
            }
        }
        else
        {
            for (int i = 0; i < view.Items.Count; i++)
                items.Add(i == listIndex ? item with { Quantity = item.Quantity - n } : view.Items[i]);
        }

        bool removedEmptyBag = n >= item.Quantity && item.Section == "backpack_attach" && item.BagItems <= 0;
        return removedEmptyBag
            ? view with { BagWidth = 0, BagHeight = 0, Items = items }
            : view with { Items = items };
    }

    /// <summary>
    /// Gets the current <see cref="InventoryView"/> for <paramref name="owner"/> from <paramref name="shown"/>, or null.
    /// </summary>
    public static InventoryView? GridOf(WorldSnapshot shown, ItemOwner owner) => owner.Holder switch
    {
        ItemHolder.Character => CharacterOf(shown, owner.Character)?.ItemGrid,
        ItemHolder.Site => shown.Machines.FirstOrDefault(m => m.Site == owner.Site)?.Storage,
        _ => null,
    };

    /// <summary>
    /// Finds character <paramref name="id"/> in <paramref name="shown"/>, or null.
    /// </summary>
    public static CharacterSnapshot? CharacterOf(WorldSnapshot shown, CharacterId id)
    {
        for (int i = 0; i < shown.Characters.Count; i++)
            if (shown.Characters[i].Id == id) return shown.Characters[i];

        return null;
    }

    #endregion

    #region Placement & Swaps

    /// <summary>
    /// Places <paramref name="item"/> at (<paramref name="x"/>, <paramref name="y"/>) of <paramref name="section"/> in <paramref name="view"/>:
    /// clamps to section bounds, merges matching stacks (leaving any overflow as remainder), or swaps with one non-locked overlapping item when
    /// <paramref name="allowSwap"/> is set. Returns null if refused (invalid bounds, 2+ overlaps, locked item, or unstackable overlap with swap off).
    /// </summary>
    public static PlaceResult? PlaceAt(InventoryView view, string section, InventoryItemView item, int stackLimit, int x, int y,
        bool allowSwap, GameRecord? bagRecord = null)
    {
        if (item.Rotated && !InventoryCommands.IsGridSection(section))
            item = item with { Width = item.Height, Height = item.Width, Rotated = false };

        var (gw, gh) = SectionBounds(view, section);
        bool singleSlot = gw == 0 && gh == 0;
        int cx = 0, cy = 0;
        if (!singleSlot)
        {
            if (item.Width <= 0 || item.Height <= 0 || item.Width > gw || item.Height > gh) return null;

            cx = Math.Clamp(x, 0, gw - item.Width);
            cy = Math.Clamp(y, 0, gh - item.Height);
        }

        int overlapIdx = -1;
        for (int i = 0; i < view.Items.Count; i++)
        {
            var o = view.Items[i];
            if (o.Section != section) continue;

            bool hits = singleSlot || (cx < o.X + o.Width && o.X < cx + item.Width && cy < o.Y + o.Height && o.Y < cy + item.Height);
            if (!hits) continue;
            if (overlapIdx >= 0) return null;

            overlapIdx = i;
        }

        int limit = singleSlot ? 1 : Math.Max(1, stackLimit);
        var items = new List<InventoryItemView>(view.Items.Count + 1);
        items.AddRange(view.Items);

        if (overlapIdx >= 0)
            return PlaceOnOverlap(view, items, overlapIdx, section, item, limit, cx, cy, singleSlot, allowSwap, bagRecord);

        int placed = Math.Min(limit, item.Quantity);
        items.Add(item with { Index = NextIndex(items), Section = section, X = cx, Y = cy, Quantity = placed });
        var remainder = placed < item.Quantity ? item with { Quantity = item.Quantity - placed } : null;
        var updated = ApplyBagBounds(view with { Items = items }, section, item, bagRecord);
        return new PlaceResult(updated, placed, null, remainder);
    }

    /// <summary>
    /// Resolves placing <paramref name="item"/> onto a single overlapping item at <paramref name="overlapIdx"/> (stack merge or swap).
    /// </summary>
    static PlaceResult? PlaceOnOverlap(InventoryView view, List<InventoryItemView> items, int overlapIdx, string section, InventoryItemView item,
        int limit, int cx, int cy, bool singleSlot, bool allowSwap, GameRecord? bagRecord)
    {
        var existing = items[overlapIdx];
        if (existing.Lock is not null) return null;

        if (!singleSlot && CanStack(existing, item, limit))
        {
            int room = limit - existing.Quantity;
            if (room <= 0) return null;

            int add = Math.Min(room, item.Quantity);
            items[overlapIdx] = existing with { X = cx, Y = cy, Quantity = existing.Quantity + add };
            var remainder = add < item.Quantity ? item with { Quantity = item.Quantity - add } : null;
            return new PlaceResult(view with { Items = items }, add, null, remainder);
        }

        if (!allowSwap || item.Quantity > limit) return null;
        if (section == "backpack_attach" && (existing.BagItems > 0 || item.BagItems > 0)) return null;

        items.RemoveAt(overlapIdx);
        for (int i = 0; i < items.Count; i++)
            if (items[i].Index > existing.Index) items[i] = items[i] with { Index = items[i].Index - 1 };

        items.Add(item with { Index = NextIndex(items), Section = section, X = cx, Y = cy });
        var updated = ApplyBagBounds(view with { Items = items }, section, item, bagRecord);
        return new PlaceResult(updated, item.Quantity, existing, null);
    }

    /// <summary>
    /// Updates <see cref="InventoryView.BagWidth"/> / <see cref="InventoryView.BagHeight"/> when an empty bag is equipped into
    /// <c>backpack_attach</c>.
    /// </summary>
    static InventoryView ApplyBagBounds(InventoryView view, string section, InventoryItemView item, GameRecord? bagRecord)
    {
        if (section != "backpack_attach" || item.BagItems != 0 || bagRecord is not { Type: FcsRecordType.Container }) return view;

        int bw = bagRecord.GetInt("storage size width");
        int bh = bagRecord.GetInt("storage size height");
        return bw > 0 && bh > 0 ? view with { BagWidth = bw, BagHeight = bh } : view;
    }

    /// <summary>
    /// Validates whether <paramref name="section"/> of <paramref name="into"/> accepts <paramref name="item"/> using the same rules as
    /// <see cref="HeldItems"/> and <see cref="InventoryCommands.SlotRefusal(string, FcsRecordType, int, int, bool)"/>.
    /// </summary>
    public static bool CanPlaceInSection(WorldSnapshot shown, ItemOwner into, string section, InventoryItemView item, GameDatabase? db)
    {
        if (db?.Find(item.Record) is not { } rec) return InventoryCommands.IsGridSection(section);

        int attachSlot = AttachSlotOf(rec);
        CharacterSnapshot? character = into.Holder == ItemHolder.Character ? CharacterOf(shown, into.Character) : null;
        bool wearable = WearableBy(rec, character, section);

        if (InventoryCommands.SlotRefusal(section, rec.Type, attachSlot, item.BagItems, wearable) is not null) return false;

        if (character is not null)
        {
            if (section == "main" && MainClosed(character)) return false;
            if (character.ClosedSlots.Contains(section) && !RaceLimiter.OpensClosed(WearAskOf(character, rec.StringId, section))) return false;
            if (InventoryCommands.LimbSlotOf(section) is >= 0 and var limbSlot && !LimbSlotAccepts(character, rec, limbSlot)) return false;
        }

        if (into.Holder == ItemHolder.Site && section == "main")
        {
            var machine = shown.Machines.FirstOrDefault(m => m.Site == into.Site);
            if (machine is { IsStorage: true } && db.Find(machine.Record) is { } siteRec && !StorageTakesByHand(siteRec, rec)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether prosthetic slot <paramref name="limbSlot"/> on <paramref name="character"/> accepts prosthetic record <paramref name="rec"/>.
    /// </summary>
    static bool LimbSlotAccepts(CharacterSnapshot character, GameRecord rec, int limbSlot)
    {
        if (rec.Type != FcsRecordType.LimbReplacement || LimbReplacement.LimbSlotOf(rec) != limbSlot) return false;

        var state = (LimbState)((character.LimbBits >> (limbSlot * 2)) & 3);
        return state is LimbState.Stump or LimbState.Replaced;
    }

    /// <summary>
    /// Whether a storage building record accepts <paramref name="item"/> by hand (mirrors <c>MachineData.TakesByHand</c>).
    /// </summary>
    public static bool StorageTakesByHand(GameRecord siteRec, GameRecord item)
    {
        var limit = siteRec.GetReferences("storage limit");
        if (limit.Count > 0)
        {
            for (int i = 0; i < limit.Count; i++)
                if (string.Equals(limit[i].TargetStringId, item.StringId, StringComparison.Ordinal)) return true;

            return false;
        }

        var types = siteRec.GetReferences("storage item types");
        if (types.Count > 0)
        {
            int itemType = (int)item.Type;
            for (int i = 0; i < types.Count; i++)
                if (types[i].Values.Value0 == itemType) return true;

            return false;
        }

        return true;
    }

    #endregion

    #region Auto-Add & Auto-Equip

    /// <summary>
    /// Adds <paramref name="item"/> into a character's inventory mirroring <see cref="InventoryCommands.MoveInto"/> (worn bag first when
    /// <paramref name="bagFirst"/>, then free equipment or bag slot when <paramref name="tryEquip"/>, then main grid), returning units moved.
    /// </summary>
    public static int AddAutoToCharacter(InventoryView view, WorldSnapshot shown, ItemOwner owner, InventoryItemView item, bool bagFirst,
        bool tryEquip, GameDatabase? db, out InventoryView updated)
    {
        updated = view;
        int total = 0;
        var remaining = item;
        var character = CharacterOf(shown, owner.Character);
        var rec = db is null || string.IsNullOrEmpty(item.Record) ? null : db.Find(item.Record);

        if (bagFirst && view.BagWidth > 0 && item.BagItems <= 0)
        {
            int bagLimit = StackLimitOf(remaining, shown, owner, "backpack_content", db);
            int inBag = AddAuto(updated, "backpack_content", remaining, bagLimit, out updated);
            total += inBag;
            if (inBag >= remaining.Quantity) return total;

            remaining = remaining with { Quantity = remaining.Quantity - inBag };
        }

        if (tryEquip && rec is not null && remaining.Quantity > 0)
        {
            if (TryEquip(updated, character, remaining with { Quantity = 1 }, rec, out var equipped))
            {
                updated = equipped;
                total++;
                if (remaining.Quantity == 1) return total;

                remaining = remaining with { Quantity = remaining.Quantity - 1 };
            }
            else if (remaining.Quantity == 1 && TryWearBag(updated, character, remaining, rec, out var wornBag))
            {
                updated = wornBag;
                return total + 1;
            }
        }

        if (character is not null && MainClosed(character)) return total;

        int mainLimit = StackLimitOf(remaining, shown, owner, "main", db);
        total += AddAuto(updated, "main", remaining, mainLimit, out updated);
        return total;
    }

    /// <summary>
    /// Equips one unit of <paramref name="item"/> into its free equipment slot (<c>back</c>/<c>hip</c> or single worn slot), mirroring
    /// <see cref="InventoryCommands.TryEquip"/>.
    /// </summary>
    public static bool TryEquip(InventoryView view, CharacterSnapshot? character, InventoryItemView item, GameRecord rec, out InventoryView updated)
    {
        updated = view;
        if (item.Quantity != 1) return false;

        var upright = item.Rotated ? item with { Width = item.Height, Height = item.Width, Rotated = false } : item;
        int attachSlot = AttachSlotOf(rec);
        string[] sections = attachSlot == (int)AttachSlot.Weapon ? ["back", "hip"]
            : SlotSection(attachSlot) is { } worn && worn != "backpack_attach" ? [worn]
            : [];

        foreach (string section in sections)
        {
            if (character is not null && character.ClosedSlots.Contains(section)
                && !RaceLimiter.OpensClosed(WearAskOf(character, rec.StringId, section)))
            {
                continue;
            }

            if (!WearableBy(rec, character, section)) continue;

            if (!InventoryCommands.LiesInCells(section))
            {
                if (view.Items.Any(i => i.Section == section)) continue;

                var items = new List<InventoryItemView>(view.Items.Count + 1);
                items.AddRange(view.Items);
                items.Add(upright with { Index = NextIndex(items), Section = section, X = 0, Y = 0 });
                updated = view with { Items = items };
                return true;
            }

            var (sw, sh) = InventoryCommands.SectionSize(section);
            var list = new List<InventoryItemView>(view.Items);
            if (!FindFirstFree(list, section, upright.Width, upright.Height, sw, sh, out int fx, out int fy)) continue;

            list.Add(upright with { Index = NextIndex(list), Section = section, X = fx, Y = fy });
            updated = view with { Items = list };
            return true;
        }

        return false;
    }

    /// <summary>
    /// Wears a backpack in a free <c>backpack_attach</c> slot, mirroring <see cref="InventoryCommands.TryWearBag"/>.
    /// </summary>
    public static bool TryWearBag(InventoryView view, CharacterSnapshot? character, InventoryItemView item, GameRecord rec,
        out InventoryView updated)
    {
        updated = view;
        if (item.Quantity != 1 || AttachSlotOf(rec) != (int)AttachSlot.Backpack) return false;
        if (view.Items.Any(i => i.Section == "backpack_attach")) return false;
        if (!WearableBy(rec, character, "backpack_attach")) return false;

        var upright = item.Rotated ? item with { Width = item.Height, Height = item.Width, Rotated = false } : item;
        var items = new List<InventoryItemView>(view.Items.Count + 1);
        items.AddRange(view.Items);
        items.Add(upright with { Index = NextIndex(items), Section = "backpack_attach", X = 0, Y = 0 });
        updated = ApplyBagBounds(view with { Items = items }, "backpack_attach", upright, rec);
        return true;
    }

    /// <summary>
    /// Fits a prosthetic limb onto a matching stump slot, mirroring <see cref="InventoryCommands.TryFitLimb"/>.
    /// </summary>
    public static bool TryFitLimb(InventoryView view, CharacterSnapshot? character, InventoryItemView item, GameRecord rec,
        out InventoryView updated)
    {
        updated = view;
        if (character is null || item.Quantity != 1 || rec.Type != FcsRecordType.LimbReplacement) return false;

        int limbSlot = LimbReplacement.LimbSlotOf(rec);
        if (limbSlot is < 0 or > 3) return false;

        var state = (LimbState)((character.LimbBits >> (limbSlot * 2)) & 3);
        if (state != LimbState.Stump) return false;

        string section = limbSlot switch
        {
            0 => "left_arm_replace",
            1 => "right_arm_replace",
            2 => "left_leg_replace",
            _ => "right_leg_replace",
        };
        if (view.Items.Any(i => i.Section == section)) return false;

        var upright = item.Rotated ? item with { Width = item.Height, Height = item.Width, Rotated = false } : item;
        var items = new List<InventoryItemView>(view.Items.Count + 1);
        items.AddRange(view.Items);
        items.Add(upright with { Index = NextIndex(items), Section = section, X = 0, Y = 0 });
        updated = view with { Items = items };
        return true;
    }

    /// <summary>
    /// Adds as many units of <paramref name="item"/> as fit into <paramref name="section"/> of <paramref name="view"/> (merging onto existing
    /// stacks first, then placing at top-left free cells), returning the number of units placed.
    /// </summary>
    public static int AddAuto(InventoryView view, string section, InventoryItemView item, int stackLimit, out InventoryView updated)
    {
        updated = view;
        var (gw, gh) = SectionBounds(view, section);
        if (gw <= 0 || gh <= 0 || item.Quantity <= 0) return 0;

        var items = new List<InventoryItemView>(view.Items.Count + 1);
        items.AddRange(view.Items);
        int left = item.Quantity;

        if (stackLimit > 1)
        {
            for (int i = 0; i < items.Count && left > 0; i++)
            {
                var existing = items[i];
                if (existing.Section != section || !CanStack(existing, item, stackLimit)) continue;

                int room = stackLimit - existing.Quantity;
                int add = Math.Min(room, left);
                items[i] = existing with { Quantity = existing.Quantity + add };
                left -= add;
            }
        }

        while (left > 0)
        {
            if (!FindFirstFree(items, section, item.Width, item.Height, gw, gh, out int fx, out int fy)) break;

            int add = Math.Min(stackLimit, left);
            items.Add(item with { Index = NextIndex(items), Section = section, X = fx, Y = fy, Quantity = add });
            left -= add;
        }

        int moved = item.Quantity - left;
        if (moved > 0) updated = view with { Items = items };
        return moved;
    }

    #endregion

    #region Arrange

    /// <summary>
    /// Arranges <paramref name="section"/> of <paramref name="view"/> mirroring <see cref="InventoryCommands.Arrange(Inventory, bool)"/>
    /// (sorted by longest side, area, then width descending, merging stacks), or returns null if the items do not fit.
    /// </summary>
    public static InventoryView? ArrangeSection(InventoryView view, string section, Func<InventoryItemView, int> stackLimitOf)
    {
        var (gw, gh) = SectionBounds(view, section);
        if (gw <= 0 || gh <= 0) return null;

        var kept = new List<InventoryItemView>(view.Items.Count);
        var sorting = new List<InventoryItemView>();
        for (int i = 0; i < view.Items.Count; i++)
        {
            if (view.Items[i].Section == section) sorting.Add(view.Items[i]);
            else kept.Add(view.Items[i]);
        }

        if (sorting.Count == 0) return null;

        Func<InventoryItemView, long>[] orders =
        [
            static i => Math.Max(i.Width, i.Height),
            static i => i.Width * (long)i.Height,
            static i => i.Width,
        ];

        foreach (var order in orders)
        {
            var trial = view with { Items = [.. kept] };
            bool allFit = true;
            foreach (var item in sorting.OrderByDescending(order))
            {
                int limit = stackLimitOf(item);
                if (AddAuto(trial, section, item, limit, out var next) < item.Quantity)
                {
                    allFit = false;
                    break;
                }

                trial = next;
            }

            if (allFit) return Reindex(trial);
        }

        return null;
    }

    /// <summary>
    /// Arranges trade stock items mirroring <see cref="InventoryCommands.Arrange(Inventory)"/>, growing height when needed; null if unchanged.
    /// </summary>
    public static (IReadOnlyList<TradeItemView> Stock, int Height)? ArrangeTradeStock(IReadOnlyList<TradeItemView> stock, int width, int height,
        Func<TradeItemView, int> stackLimitOf)
    {
        if (stock.Count == 0 || width <= 0 || height <= 0) return null;

        Func<TradeItemView, long>[] orders =
        [
            static i => Math.Max(i.Width, i.Height),
            static i => i.Width * (long)i.Height,
            static i => i.Width,
        ];

        foreach (var order in orders)
        {
            var placed = new List<TradeItemView>(stock.Count);
            bool allFit = true;
            foreach (var item in stock.OrderByDescending(order))
            {
                int limit = stackLimitOf(item);
                if (!PlaceTradeAuto(placed, item, limit, width, height))
                {
                    allFit = false;
                    break;
                }
            }

            if (allFit)
            {
                for (int i = 0; i < placed.Count; i++) placed[i] = placed[i] with { Index = i };
                return (placed, height);
            }
        }

        return null;
    }

    /// <summary>
    /// Places <paramref name="item"/> into <paramref name="placed"/> (merging matching stock stacks, then first free cell) without growing height.
    /// </summary>
    static bool PlaceTradeAuto(List<TradeItemView> placed, TradeItemView item, int limit, int gw, int gh)
    {
        int left = item.Quantity;
        if (limit > 1)
        {
            for (int i = 0; i < placed.Count && left > 0; i++)
            {
                var ex = placed[i];
                if (!CanStackTrade(ex, item, limit)) continue;

                int add = Math.Min(limit - ex.Quantity, left);
                placed[i] = ex with { Quantity = ex.Quantity + add, Price = ex.Price + ex.UnitPrice * add };
                left -= add;
            }
        }

        while (left > 0)
        {
            if (!FindFirstFreeTrade(placed, item.Width, item.Height, gw, gh, out int fx, out int fy)) return false;

            int add = Math.Min(limit, left);
            placed.Add(item with { X = fx, Y = fy, Quantity = add, Price = item.UnitPrice * add });
            left -= add;
        }

        return true;
    }

    /// <summary>
    /// Reassigns sequential <see cref="InventoryItemView.Index"/> values matching <c>Inventory.Shown()</c> order.
    /// </summary>
    static InventoryView Reindex(InventoryView view)
    {
        var items = new List<InventoryItemView>(view.Items.Count);
        for (int i = 0; i < view.Items.Count; i++) items.Add(view.Items[i] with { Index = i });
        return view with { Items = items };
    }

    #endregion

    #region Bounds, Stacking & Record Info

    /// <summary>
    /// The cell dimensions of <paramref name="section"/> in <paramref name="view"/> ((0, 0) for single-slot sections).
    /// </summary>
    public static (int Width, int Height) SectionBounds(InventoryView view, string section) => section switch
    {
        "main" => (view.Width, view.Height),
        "backpack_content" => (view.BagWidth, view.BagHeight),
        _ when InventoryCommands.LiesInCells(section) => InventoryCommands.SectionSize(section),
        _ => (0, 0),
    };

    /// <summary>
    /// Whether a footprint of (<paramref name="w"/>, <paramref name="h"/>) at (<paramref name="x"/>, <paramref name="y"/>) is free in
    /// <paramref name="section"/>.
    /// </summary>
    public static bool IsFree(List<InventoryItemView> items, string section, int x, int y, int w, int h, int gw, int gh)
    {
        if (x < 0 || y < 0 || x + w > gw || y + h > gh) return false;
        for (int i = 0; i < items.Count; i++)
        {
            var o = items[i];
            if (o.Section != section) continue;
            if (x < o.X + o.Width && o.X < x + w && y < o.Y + o.Height && o.Y < y + h) return false;
        }

        return true;
    }

    /// <summary>
    /// First top-left cell where (<paramref name="w"/>, <paramref name="h"/>) fits in <paramref name="section"/>.
    /// </summary>
    public static bool FindFirstFree(List<InventoryItemView> items, string section, int w, int h, int gw, int gh, out int fx, out int fy)
    {
        for (int y = 0; y + h <= gh; y++)
        {
            for (int x = 0; x + w <= gw; x++)
            {
                if (!IsFree(items, section, x, y, w, h, gw, gh)) continue;

                (fx, fy) = (x, y);
                return true;
            }
        }

        (fx, fy) = (0, 0);
        return false;
    }

    /// <summary>
    /// First top-left cell where (<paramref name="w"/>, <paramref name="h"/>) fits in trade stock <paramref name="items"/>.
    /// </summary>
    public static bool FindFirstFreeTrade(List<TradeItemView> items, int w, int h, int gw, int gh, out int fx, out int fy)
    {
        for (int y = 0; y + h <= gh; y++)
        {
            for (int x = 0; x + w <= gw; x++)
            {
                bool free = true;
                for (int i = 0; i < items.Count; i++)
                {
                    var o = items[i];
                    if (x < o.X + o.Width && o.X < x + w && y < o.Y + o.Height && o.Y < y + h)
                    {
                        free = false;
                        break;
                    }
                }

                if (!free) continue;

                (fx, fy) = (x, y);
                return true;
            }
        }

        (fx, fy) = (0, 0);
        return false;
    }

    /// <summary>
    /// Next available snapshot index for an appended item in <paramref name="items"/>.
    /// </summary>
    public static int NextIndex(List<InventoryItemView> items)
    {
        int next = 0;
        for (int i = 0; i < items.Count; i++)
            if (items[i].Index >= next) next = items[i].Index + 1;

        return next;
    }

    /// <summary>
    /// Next available snapshot index for an appended trade item in <paramref name="items"/>.
    /// </summary>
    public static int NextTradeIndex(List<TradeItemView> items)
    {
        int next = 0;
        for (int i = 0; i < items.Count; i++)
            if (items[i].Index >= next) next = items[i].Index + 1;

        return next;
    }

    /// <summary>
    /// Whether <paramref name="incoming"/> can stack onto <paramref name="existing"/> under <paramref name="limit"/>.
    /// </summary>
    public static bool CanStack(InventoryItemView existing, InventoryItemView incoming, int limit) =>
        limit > 1
        && existing.Quantity < limit
        && existing.Record == incoming.Record
        && existing.Material == incoming.Material
        && existing.Colour == incoming.Colour
        && existing.Quality == incoming.Quality
        && existing.Company == incoming.Company
        && existing.Crafter == incoming.Crafter
        && existing.ModTag == incoming.ModTag
        && existing.Tags == incoming.Tags
        && existing.StolenFrom == incoming.StolenFrom
        && existing.Charge is null && incoming.Charge is null
        && existing.BagItems < 0 && incoming.BagItems < 0
        && existing.Lock is null && incoming.Lock is null;

    /// <summary>
    /// Whether trade item <paramref name="incoming"/> can stack onto <paramref name="existing"/> under <paramref name="limit"/>.
    /// </summary>
    public static bool CanStackTrade(TradeItemView existing, TradeItemView incoming, int limit) =>
        limit > 1
        && existing.Quantity < limit
        && existing.Record == incoming.Record
        && existing.Material == incoming.Material
        && existing.Colour == incoming.Colour
        && existing.Quality == incoming.Quality
        && existing.Company == incoming.Company
        && existing.ModTag == incoming.ModTag
        && existing.Tags == incoming.Tags
        && existing.StolenFrom == incoming.StolenFrom
        && existing.Buyback == incoming.Buyback
        && existing.Charge is null && incoming.Charge is null
        && existing.BagItems < 0 && incoming.BagItems < 0
        && existing.Lock is null && incoming.Lock is null;

    /// <summary>
    /// Builds a <see cref="HeldItemView"/> for <paramref name="item"/> lifted or swapped from <paramref name="from"/>.
    /// </summary>
    public static HeldItemView ToHeldView(InventoryItemView item, ItemOwner from, GameDatabase? db)
    {
        var rec = db is null || string.IsNullOrEmpty(item.Record) ? null : db.Find(item.Record);
        var (only, never) = rec is not null ? RaceLimiter.Of(rec) : ([], []);
        int attachSlot = rec is not null ? AttachSlotOf(rec) : (int)AttachSlot.None;
        string equipSection = rec is not null && SlotSection(attachSlot) is { } s ? s : "";
        return new HeldItemView(item.Record, item.Name, item.Material, rec?.Type ?? default, equipSection, item.Quantity,
            item.Width, item.Height, item.Charge, from, item.BagItems)
        {
            WornOnlyBy = only,
            WornNeverBy = never,
            Colour = item.Colour,
            DyeEnabled = item.DyeEnabled,
            Rotated = item.Rotated,
            AttachSlot = attachSlot,
            ModTag = item.ModTag,
            Tags = item.Tags,
        };
    }

    /// <summary>
    /// Converts a <see cref="TradeItemView"/> into an <see cref="InventoryItemView"/> for placement in a character grid.
    /// </summary>
    public static InventoryItemView ToInventoryView(TradeItemView item, int quantity) =>
        new(item.Index, item.Record, item.Name, item.Section, item.X, item.Y, item.Width, item.Height, quantity,
            item.Quantity > 0 ? item.Weight * quantity / item.Quantity : item.Weight, item.Quality)
        {
            Material = item.Material,
            Rotated = item.Rotated,
            Colour = item.Colour,
            DyeEnabled = item.DyeEnabled,
            Charge = item.Charge,
            Company = item.Company,
            ModTag = item.ModTag,
            Tags = item.Tags,
            Level = item.Level,
            Charges = item.Charges,
            MaxCharges = item.MaxCharges,
            StolenFrom = item.StolenFrom,
            StolenOwner = item.StolenOwner,
            Unique = item.Unique,
            Uniform = item.Uniform,
            BagItems = item.BagItems,
            Lock = item.Lock,
        };

    /// <summary>
    /// Whether <paramref name="rec"/> is money (turns into cats when taken by a player).
    /// </summary>
    public static bool IsMoney(GameRecord? rec) => rec is { Type: FcsRecordType.Item } && rec.GetInt("item function") == PlayerSystem.MoneyFunction;

    /// <summary>
    /// Whether <paramref name="rec"/> is a blueprint.
    /// </summary>
    public static bool IsBlueprint(GameRecord? rec) => rec?.Type == FcsRecordType.Blueprint;

    /// <summary>
    /// Attach slot of <paramref name="rec"/>, mirroring <c>ItemFactory</c>.
    /// </summary>
    public static int AttachSlotOf(GameRecord rec) => rec.Type switch
    {
        FcsRecordType.Crossbow => (int)AttachSlot.Weapon,
        FcsRecordType.MapItem => (int)AttachSlot.None,
        _ => rec.GetInt("slot"),
    };

    /// <summary>
    /// Equipment section name for attach slot <paramref name="slot"/>, or null.
    /// </summary>
    static string? SlotSection(int slot) => (AttachSlot)slot switch
    {
        AttachSlot.Hat => "head",
        AttachSlot.Body => "armour",
        AttachSlot.Legs => "legs",
        AttachSlot.Shirt => "shirt",
        AttachSlot.Boots => "boots",
        AttachSlot.Backpack => "backpack_attach",
        AttachSlot.Belt => "belt",
        _ => null,
    };

    /// <summary>
    /// Whether a live animal character's main grid is shut (<see cref="InventoryCommands.MainClosed"/>).
    /// </summary>
    public static bool MainClosed(CharacterSnapshot character) =>
        character.Animal && character.Body is not { Dead: true } && (character.IsPlayer || !character.Down);

    /// <summary>
    /// Whether <paramref name="character"/> may wear <paramref name="rec"/> in <paramref name="section"/>.
    /// </summary>
    public static bool WearableBy(GameRecord rec, CharacterSnapshot? character, string section)
    {
        if (character is null) return true;

        var (only, never) = RaceLimiter.Of(rec);
        return RaceLimiter.Allows(only, never, WearAskOf(character, rec.StringId, section));
    }

    /// <summary>
    /// Builds a <see cref="WearAsk"/> from snapshot character data.
    /// </summary>
    static WearAsk WearAskOf(CharacterSnapshot character, string itemRecord, string section) => new()
    {
        Item = itemRecord,
        Race = character.Appearance?.Race?.StringId ?? "",
        Animal = character.Animal,
        Section = section,
        CharacterRecord = character.RecordId,
        Character = character.LastingId.Value,
        Faction = character.Faction,
        Player = character.IsPlayer,
    };

    /// <summary>
    /// Stack limit of <paramref name="item"/> inside <paramref name="owner"/>'s <paramref name="section"/>.
    /// </summary>
    public static int StackLimitOf(InventoryItemView item, WorldSnapshot shown, ItemOwner owner, string section, GameDatabase? db)
    {
        var rec = db is null || string.IsNullOrEmpty(item.Record) ? null : db.Find(item.Record);
        if (rec is null) return Math.Max(1, item.Quantity);
        if (InventoryCommands.NeverStacks(rec.Type)) return 1;

        int start = ItemInfo.StackLimitOf(rec);
        if (section == "backpack_content" && owner.Holder == ItemHolder.Character)
        {
            var bagItem = GridOf(shown, owner)?.Items.FirstOrDefault(i => i.Section == "backpack_attach");
            var bagRec = bagItem is null || db is null ? null : db.Find(bagItem.Record);
            if (bagRec is { Type: FcsRecordType.Container })
                return ItemInfo.StackLimitIn(start, bagRec.GetInt("stackable bonus minimum", 1), bagRec.GetFloat("stackable bonus mult", 1));
        }
        else if (owner.Holder == ItemHolder.Site)
        {
            var machine = shown.Machines.FirstOrDefault(m => m.Site == owner.Site);
            var siteRec = machine is null || db is null ? null : db.Find(machine.Record);
            if (siteRec is { Type: FcsRecordType.Container })
                return ItemInfo.StackLimitIn(start, siteRec.GetInt("stackable bonus minimum", 1), siteRec.GetFloat("stackable bonus mult", 1));

            if (siteRec is not null)
            {
                int baseLimit = siteRec.GetInt("storage limit") > 0 ? 1 : start;
                float mult = siteRec.GetFloat("stackable bonus mult", 1);
                int min = siteRec.GetInt("stackable bonus minimum", 1);
                if (mult != 1 || min != 1) return ItemInfo.StackLimitIn(baseLimit, min, mult);
                return baseLimit;
            }
        }

        return start;
    }

    /// <summary>
    /// Stack limit of a shop stock item (<see cref="Shop.StockStackMult"/>).
    /// </summary>
    public static int StockStackLimitOf(string recordId, int fallbackQuantity, GameDatabase? db)
    {
        var rec = db is null || string.IsNullOrEmpty(recordId) ? null : db.Find(recordId);
        if (rec is null) return Math.Max(1, fallbackQuantity);
        if (InventoryCommands.NeverStacks(rec.Type)) return 1;

        return ItemInfo.StackLimitIn(ItemInfo.StackLimitOf(rec), 1, Shop.StockStackMult);
    }

    #endregion
}
