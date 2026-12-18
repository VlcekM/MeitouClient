using System.Diagnostics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Local echo of inventory item moves on a replica (docs/replication.md "Responsiveness"): drag-and-drop lifts and placements, right-click quick
/// moves, container/storage transfers, looting, and in-place rotation update the affected character or storage <see cref="InventoryView"/> on the next
/// render frame. Each predicted grid is stored as an absolute override per owner so replaying over a server snapshot that already applied the move
/// never double-applies or flickers, and held-item overrides settle as soon as <see cref="WorldSnapshot.HeldSerial"/> catches up.
/// </summary>
sealed class InventoryEcho
{
    #region Pending

    /// <summary>
    /// A predicted inventory grid override for one character or storage site, settling on its ping tick, its held serial, or a timeout.
    /// </summary>
    sealed record GridOverride(InventoryView Grid, uint Ping, long SentAt, long HeldSerial);

    /// <summary>
    /// The item currently lifted by a local <see cref="LiftItem"/>, kept so <see cref="PlaceHeld"/>, <see cref="ReturnHeld"/>,
    /// <see cref="GiveHeld"/>, <see cref="DropHeld"/> and <see cref="RotateHeld"/> know its exact view and source cell.
    /// </summary>
    sealed record HeldGhost(InventoryItemView Item, ItemOwner From, string OriginalSection, int OriginalX, int OriginalY, bool OriginalRotated);

    /// <summary>
    /// Pending predicted character grids by character id.
    /// </summary>
    readonly Dictionary<CharacterId, GridOverride> _characters = [];

    /// <summary>
    /// Pending predicted machine/container storage grids by site key.
    /// </summary>
    readonly Dictionary<string, GridOverride> _storages = new(StringComparer.Ordinal);

    /// <summary>
    /// The item last lifted by a local <see cref="LiftItem"/> (null when none is held or the lift was not echoed).
    /// </summary>
    HeldGhost? _held;

    /// <summary>
    /// Optional game database accessor for stack limits and item types.
    /// </summary>
    public Func<GameDatabase?>? Database { get; set; }

    /// <summary>
    /// Whether any inventory grid override is active.
    /// </summary>
    public bool Active => _characters.Count > 0 || _storages.Count > 0;

    /// <summary>
    /// Whether <paramref name="command"/> is an inventory command this echo can predict locally.
    /// </summary>
    public static bool Echoes(SimCommand command) => command is LiftItem
        or PlaceHeld
        or ReturnHeld
        or DropHeld
        or GiveHeld
        or RotateHeld
        or QuickMoveItem
        or PutInMachine
        or TakeFromMachine
        or TakeLootItem
        or PutLootItem
        or RotateItem;

    /// <summary>
    /// Applies <paramref name="command"/> against the currently shown snapshot <paramref name="shown"/> and records the resulting grid overrides.
    /// Returns whether at least one grid override was updated (used by <c>InventoryWindows</c> to avoid duplicate <c>Lifting</c>/<c>Placed</c> ghosts).
    /// </summary>
    public bool Add(SimCommand command, uint ping, WorldSnapshot shown)
    {
        long now = Stopwatch.GetTimestamp();
        return command switch
        {
            LiftItem lift => ApplyLift(lift, ping, now, shown),
            RotateHeld => ApplyRotateHeld(),
            PlaceHeld place => ApplyPlace(place, ping, now, shown),
            ReturnHeld ret => ApplyReturn(ret, ping, now, shown),
            DropHeld drop => ApplyDrop(drop, ping, now),
            GiveHeld give => ApplyGive(give, ping, now, shown),
            PutInMachine put => ApplyPutInMachine(put, ping, now, shown),
            TakeFromMachine take => ApplyTakeFromMachine(take, ping, now, shown),
            TakeLootItem take => ApplyTakeLoot(take, ping, now, shown),
            PutLootItem put => ApplyPutLoot(put, ping, now, shown),
            QuickMoveItem quick => ApplyQuickMove(quick, ping, now, shown),
            RotateItem rotate => ApplyRotateItem(rotate, ping, now, shown),
            _ => false,
        };
    }

    /// <summary>
    /// Drops overrides whose server snapshot has caught up (by <paramref name="serverHeldSerial"/>, <paramref name="serverTick"/> past the ping's
    /// answered tick, or <paramref name="timeoutSeconds"/>). Returns whether any override was removed.
    /// </summary>
    public bool Settle(long serverTick, long serverHeldSerial, ReplicaPings pings, double timeoutSeconds)
    {
        bool changed = false;
        if (_characters.Count > 0)
        {
            List<CharacterId>? done = null;
            foreach (var (id, over) in _characters)
            {
                if (!Settled(over, serverTick, serverHeldSerial, pings, timeoutSeconds)) continue;

                done ??= [];
                done.Add(id);
            }

            if (done is not null)
            {
                foreach (var id in done) _characters.Remove(id);
                changed = true;
            }
        }

        if (_storages.Count > 0)
        {
            List<string>? done = null;
            foreach (var (site, over) in _storages)
            {
                if (!Settled(over, serverTick, serverHeldSerial, pings, timeoutSeconds)) continue;

                done ??= [];
                done.Add(site);
            }

            if (done is not null)
            {
                foreach (var site in done) _storages.Remove(site);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Clears all pending inventory overrides (new world or resync).
    /// </summary>
    public void Clear()
    {
        _characters.Clear();
        _storages.Clear();
        _held = null;
    }

    /// <summary>
    /// Whether <paramref name="over"/> has been acknowledged by the server or timed out.
    /// </summary>
    static bool Settled(GridOverride over, long serverTick, long serverHeldSerial, ReplicaPings pings, double timeoutSeconds) =>
        over.HeldSerial > 0 && serverHeldSerial >= over.HeldSerial
        || SeatEcho.Applied(over.Ping, over.SentAt, serverTick, pings, timeoutSeconds);

    #endregion

    #region Showing

    /// <summary>
    /// Patches <paramref name="snapshot"/> with any pending character or storage grid overrides, returning <paramref name="snapshot"/> unchanged when
    /// none apply.
    /// </summary>
    public WorldSnapshot Apply(WorldSnapshot snapshot)
    {
        if (_characters.Count == 0 && _storages.Count == 0) return snapshot;

        CharacterSnapshot[]? chars = null;
        if (_characters.Count > 0)
        {
            for (int i = 0; i < snapshot.Characters.Count; i++)
            {
                var c = snapshot.Characters[i];
                if (!_characters.TryGetValue(c.Id, out var over) || ReferenceEquals(c.ItemGrid, over.Grid)) continue;

                chars ??= [.. snapshot.Characters];
                var copy = c.Copy();
                copy.ItemGrid = over.Grid;
                chars[i] = copy;
            }
        }

        MachineSnapshot[]? machines = null;
        if (_storages.Count > 0)
        {
            for (int i = 0; i < snapshot.Machines.Count; i++)
            {
                var m = snapshot.Machines[i];
                if (!_storages.TryGetValue(m.Site, out var over) || ReferenceEquals(m.Storage, over.Grid)) continue;

                machines ??= [.. snapshot.Machines];
                machines[i] = m with { Storage = over.Grid };
            }
        }

        if (chars is null && machines is null) return snapshot;

        return snapshot with
        {
            Characters = chars ?? snapshot.Characters,
            Machines = machines ?? snapshot.Machines,
        };
    }

    #endregion

    #region Held Commands

    /// <summary>
    /// Echoes lifting an item out of a character window or a storage/container grid.
    /// </summary>
    bool ApplyLift(LiftItem lift, uint ping, long now, WorldSnapshot shown)
    {
        _held = null;
        if (lift.From.Holder == ItemHolder.Stock) return false;
        if (lift.From.Holder == ItemHolder.Site && lift.Item.Section != "main") return false;

        var source = GridOf(shown, lift.From);
        if (source is null) return false;

        bool checkSection = lift.From.Holder == ItemHolder.Character;
        if (FindItem(source, lift.Item, checkSection) is not var (idx, item) || item.Lock is not null) return false;

        var updated = RemoveUnits(source, idx, lift.Count, out var taken);
        _held = new HeldGhost(taken, lift.From, item.Section, item.X, item.Y, item.Rotated);
        SetGrid(lift.From, updated, ping, now, lift.Serial);
        return true;
    }

    /// <summary>
    /// Rotates the tracked lifted item to match <see cref="RotateHeld"/>.
    /// </summary>
    bool ApplyRotateHeld()
    {
        if (_held is not { } h || h.Item.Width == h.Item.Height) return false;

        _held = h with { Item = h.Item with { Width = h.Item.Height, Height = h.Item.Width, Rotated = !h.Item.Rotated } };
        return true;
    }

    /// <summary>
    /// Echoes placing the lifted item into a free cell, equipment slot, or matching stack of a character or storage grid.
    /// </summary>
    bool ApplyPlace(PlaceHeld place, uint ping, long now, WorldSnapshot shown)
    {
        var ghost = _held;
        _held = null;
        if (ghost is null || place.Into.Holder == ItemHolder.Stock) return false;
        if (place.Into.Holder == ItemHolder.Site && place.Section != "main") return false;

        var target = GridOf(shown, place.Into);
        if (target is null) return false;

        int limit = StackLimitOf(ghost.Item, shown, place.Into, place.Section);
        if (PlaceAt(target, place.Section, ghost.Item, limit, place.X, place.Y) is not { } updated) return false;

        ExtendSource(ghost.From, ping, now, place.Serial);
        SetGrid(place.Into, updated, ping, now, place.Serial);
        return true;
    }

    /// <summary>
    /// Echoes returning the lifted item back to its original cell.
    /// </summary>
    bool ApplyReturn(ReturnHeld ret, uint ping, long now, WorldSnapshot shown)
    {
        var ghost = _held;
        _held = null;
        if (ghost is null) return false;

        var source = GridOf(shown, ghost.From);
        if (source is null) return false;

        var item = ghost.Item;
        if (item.Rotated != ghost.OriginalRotated)
            item = item with { Width = item.Height, Height = item.Width, Rotated = ghost.OriginalRotated };

        int limit = StackLimitOf(item, shown, ghost.From, ghost.OriginalSection);
        if (PlaceAt(source, ghost.OriginalSection, item, limit, ghost.OriginalX, ghost.OriginalY) is not { } updated) return false;

        SetGrid(ghost.From, updated, ping, now, ret.Serial);
        return true;
    }

    /// <summary>
    /// Keeps the lifted item removed from its source grid until the drop settles.
    /// </summary>
    bool ApplyDrop(DropHeld drop, uint ping, long now)
    {
        var ghost = _held;
        _held = null;
        if (ghost is null) return false;

        ExtendSource(ghost.From, ping, now, drop.Serial);
        return true;
    }

    /// <summary>
    /// Keeps the lifted item removed from its source and echoes it into the recipient's visible grid when open.
    /// </summary>
    bool ApplyGive(GiveHeld give, uint ping, long now, WorldSnapshot shown)
    {
        var ghost = _held;
        _held = null;
        if (ghost is null) return false;

        ExtendSource(ghost.From, ping, now, give.Serial);
        var receiverOwner = ItemOwner.Of(give.Target);
        var receiver = GridOf(shown, receiverOwner);
        if (receiver is null) return true;

        var rec = RecordOf(ghost.Item.Record);
        if (IsMoney(rec)) return true;

        if (AddAutoToCharacter(receiver, shown, receiverOwner, ghost.Item, bagFirst: false, out var updated) > 0)
            SetGrid(receiverOwner, updated, ping, now, give.Serial);

        return true;
    }

    #endregion

    #region Quick Moves

    /// <summary>
    /// Echoes moving an item from a character into a storage or container grid (<see cref="PutInMachine"/> with <c>Slot &lt; 0</c>).
    /// </summary>
    bool ApplyPutInMachine(PutInMachine put, uint ping, long now, WorldSnapshot shown)
    {
        if (put.Slot >= 0) return false;

        var srcOwner = ItemOwner.Of(put.Character);
        var dstOwner = ItemOwner.AtSite(put.Site);
        var src = GridOf(shown, srcOwner);
        var dst = GridOf(shown, dstOwner);
        if (src is null || dst is null) return false;

        if (FindItem(src, put.Item) is not var (idx, item) || item.Lock is not null) return false;
        if (!InventoryCommands.IsMovableSection(item.Section) || item.BagItems > 0) return false;

        var rec = RecordOf(item.Record);
        if (IsBlueprint(rec) || rec?.Type == FcsRecordType.LimbReplacement) return false;

        int want = put.Count <= 0 ? item.Quantity : Math.Min(put.Count, item.Quantity);
        int limit = StackLimitOf(item, shown, dstOwner, "main");
        InventoryView updatedDst;
        int moved;
        if (put.X >= 0)
        {
            if (PlaceAt(dst, "main", item with { Quantity = want }, limit, put.X, put.Y) is not { } placed) return false;
            (updatedDst, moved) = (placed, want);
        }
        else
        {
            moved = AddAuto(dst, "main", item with { Quantity = want }, limit, out updatedDst);
            if (moved <= 0) return false;
        }

        var updatedSrc = RemoveUnits(src, idx, moved, out _);
        SetGrid(srcOwner, updatedSrc, ping, now, 0);
        SetGrid(dstOwner, updatedDst, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes taking an item out of a storage or container grid into a character (<see cref="TakeFromMachine"/> with <c>Slot &lt; 0</c>).
    /// </summary>
    bool ApplyTakeFromMachine(TakeFromMachine take, uint ping, long now, WorldSnapshot shown)
    {
        if (take.Slot >= 0) return false;

        var srcOwner = ItemOwner.AtSite(take.Site);
        var dstOwner = ItemOwner.Of(take.Character);
        var src = GridOf(shown, srcOwner);
        var dst = GridOf(shown, dstOwner);
        if (src is null || dst is null) return false;

        if (FindByIndex(src, take.Index) is not var (idx, item) || item.StealChance is not null) return false;

        var rec = RecordOf(item.Record);
        if (IsBlueprint(rec)) return false;

        if (IsMoney(rec))
        {
            SetGrid(srcOwner, RemoveUnits(src, idx, item.Quantity, out _), ping, now, 0);
            return true;
        }

        int want = take.Count <= 0 ? item.Quantity : Math.Min(take.Count, item.Quantity);
        int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, take.BagFirst, out var updatedDst);
        if (moved <= 0) return false;

        SetGrid(srcOwner, RemoveUnits(src, idx, moved, out _), ping, now, 0);
        SetGrid(dstOwner, updatedDst, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes taking an item from the open loot body into a character (<see cref="TakeLootItem"/>).
    /// </summary>
    bool ApplyTakeLoot(TakeLootItem take, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.OpenLoot.IsNone) return false;

        var receiver = take.Receiver.IsNone ? shown.LootOpener : take.Receiver;
        if (receiver.IsNone) return false;

        var srcOwner = ItemOwner.Of(shown.OpenLoot);
        var dstOwner = ItemOwner.Of(receiver);
        var src = GridOf(shown, srcOwner);
        var dst = GridOf(shown, dstOwner);
        if (src is null || dst is null) return false;

        if (FindItem(src, take.Item) is not var (idx, item) || item.StealChance is not null || item.Lock is not null) return false;

        var rec = RecordOf(item.Record);
        if (IsBlueprint(rec)) return false;

        if (IsMoney(rec))
        {
            SetGrid(srcOwner, RemoveUnits(src, idx, item.Quantity, out _), ping, now, 0);
            return true;
        }

        int want = take.Count <= 0 ? item.Quantity : Math.Min(take.Count, item.Quantity);
        int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, take.BagFirst, out var updatedDst);
        if (moved <= 0) return false;

        SetGrid(srcOwner, RemoveUnits(src, idx, moved, out _), ping, now, 0);
        SetGrid(dstOwner, updatedDst, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes putting an item from a character into the open loot body (<see cref="PutLootItem"/>).
    /// </summary>
    bool ApplyPutLoot(PutLootItem put, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.OpenLoot.IsNone) return false;

        var srcOwner = ItemOwner.Of(put.Character);
        var dstOwner = ItemOwner.Of(shown.OpenLoot);
        var src = GridOf(shown, srcOwner);
        var dst = GridOf(shown, dstOwner);
        if (src is null || dst is null) return false;

        if (FindItem(src, put.Item) is not var (idx, item) || item.Lock is not null) return false;
        if (!InventoryCommands.IsMovableSection(item.Section) || item.Section == "backpack_attach" && item.BagItems > 0) return false;

        var rec = RecordOf(item.Record);
        if (IsBlueprint(rec) || IsMoney(rec)) return false;

        int want = put.Count <= 0 ? item.Quantity : Math.Min(put.Count, item.Quantity);
        int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, put.BagFirst, out var updatedDst);
        if (moved <= 0) return false;

        SetGrid(srcOwner, RemoveUnits(src, idx, moved, out _), ping, now, 0);
        SetGrid(dstOwner, updatedDst, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes a right-click quick move between two character windows or between one character's main grid, bag, and equipment slots.
    /// </summary>
    bool ApplyQuickMove(QuickMoveItem quick, uint ping, long now, WorldSnapshot shown)
    {
        var srcOwner = ItemOwner.Of(quick.Character);
        var src = GridOf(shown, srcOwner);
        if (src is null) return false;

        if (FindItem(src, quick.Item) is not var (idx, item) || item.Lock is not null) return false;

        var rec = RecordOf(item.Record);
        if (IsBlueprint(rec)) return false;

        if (IsMoney(rec))
        {
            SetGrid(srcOwner, RemoveUnits(src, idx, item.Quantity, out _), ping, now, 0);
            return true;
        }

        if (!quick.Into.IsNone) return ApplyQuickMoveInto(quick, srcOwner, src, idx, item, ping, now, shown);

        return ApplyQuickMoveOwn(quick, srcOwner, src, idx, item, rec, ping, now, shown);
    }

    /// <summary>
    /// Echoes a right-click move into another open character window.
    /// </summary>
    bool ApplyQuickMoveInto(QuickMoveItem quick, ItemOwner srcOwner, InventoryView src, int idx, InventoryItemView item, uint ping, long now,
        WorldSnapshot shown)
    {
        if (quick.Into == quick.Character || !InventoryCommands.IsMovableSection(item.Section)) return false;
        if (item.Section == "backpack_attach" && item.BagItems > 0) return false;

        var dstOwner = ItemOwner.Of(quick.Into);
        var dst = GridOf(shown, dstOwner);
        if (dst is null) return false;

        int want = quick.All ? item.Quantity : 1;
        int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, quick.IntoBag, out var updatedDst);
        if (moved <= 0) return false;

        SetGrid(srcOwner, RemoveUnits(src, idx, moved, out _), ping, now, 0);
        SetGrid(dstOwner, updatedDst, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes a right-click move within one character's own inventory (worn to grid, grid to bag, bag to grid).
    /// </summary>
    bool ApplyQuickMoveOwn(QuickMoveItem quick, ItemOwner owner, InventoryView grid, int idx, InventoryItemView item, GameRecord? rec, uint ping,
        long now, WorldSnapshot shown)
    {
        if (InventoryCommands.IsEquipmentSection(item.Section))
        {
            if (item.Section == "backpack_attach") return false;

            int want = quick.All ? item.Quantity : 1;
            var without = RemoveUnits(grid, idx, want, out var taken);
            int limit = StackLimitOf(taken, shown, owner, "main");
            int moved = AddAuto(without, "main", taken, limit, out var placed);
            if (moved <= 0 && quick.BagOpen && grid.BagWidth > 0 && item.BagItems < 0)
            {
                int bagLimit = StackLimitOf(taken, shown, owner, "backpack_content");
                moved = AddAuto(without, "backpack_content", taken, bagLimit, out placed);
            }

            if (moved <= 0) return false;

            SetGrid(owner, placed, ping, now, 0);
            return true;
        }

        if (rec is null || CanAutoEquip(rec) || rec.Type == FcsRecordType.LimbReplacement) return false;

        string? destSection = item.Section == "backpack_content" ? "main"
            : item.Section == "main" && quick.BagOpen && grid.BagWidth > 0 && item.BagItems < 0 ? "backpack_content"
            : null;
        if (destSection is null) return false;

        int count = quick.All ? item.Quantity : 1;
        var removed = RemoveUnits(grid, idx, count, out var moving);
        int destLimit = StackLimitOf(moving, shown, owner, destSection);
        int added = AddAuto(removed, destSection, moving, destLimit, out var updated);
        if (added <= 0) return false;

        if (added < count)
        {
            removed = RemoveUnits(grid, idx, added, out moving);
            AddAuto(removed, destSection, moving, destLimit, out updated);
        }

        SetGrid(owner, updated, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes an in-place item rotation (<see cref="RotateItem"/>) in a character's grid.
    /// </summary>
    bool ApplyRotateItem(RotateItem rotate, uint ping, long now, WorldSnapshot shown)
    {
        var owner = ItemOwner.Of(rotate.Character);
        var grid = GridOf(shown, owner);
        if (grid is null) return false;

        if (FindItem(grid, rotate.Item) is not var (idx, item) || !InventoryCommands.IsGridSection(item.Section) || item.Width == item.Height)
            return false;

        var turned = item with { Width = item.Height, Height = item.Width, Rotated = !item.Rotated };
        var (gw, gh) = SectionBounds(grid, item.Section);
        if (gw <= 0 || gh <= 0) return false;

        var without = grid.Items.Where((_, i) => i != idx).ToList();
        if (IsFree(without, item.Section, item.X, item.Y, turned.Width, turned.Height, gw, gh))
        {
            var items = new List<InventoryItemView>(grid.Items);
            items[idx] = turned;
            SetGrid(owner, grid with { Items = items }, ping, now, 0);
            return true;
        }

        if (!FindFirstFree(without, item.Section, turned.Width, turned.Height, gw, gh, out int nx, out int ny)) return false;

        var moved = new List<InventoryItemView>(grid.Items);
        moved[idx] = turned with { X = nx, Y = ny };
        SetGrid(owner, grid with { Items = moved }, ping, now, 0);
        return true;
    }

    #endregion

    #region Grid Helpers

    /// <summary>
    /// Gets the current <see cref="InventoryView"/> for <paramref name="owner"/> from <paramref name="shown"/>, or null.
    /// </summary>
    static InventoryView? GridOf(WorldSnapshot shown, ItemOwner owner) => owner.Holder switch
    {
        ItemHolder.Character => shown.Characters.FirstOrDefault(c => c.Id == owner.Character)?.ItemGrid,
        ItemHolder.Site => shown.Machines.FirstOrDefault(m => m.Site == owner.Site)?.Storage,
        _ => null,
    };

    /// <summary>
    /// Stores a predicted grid override for <paramref name="owner"/>.
    /// </summary>
    void SetGrid(ItemOwner owner, InventoryView grid, uint ping, long now, long heldSerial)
    {
        var over = new GridOverride(grid, ping, now, heldSerial);
        if (owner.Holder == ItemHolder.Character) _characters[owner.Character] = over;
        else if (owner.Holder == ItemHolder.Site) _storages[owner.Site] = over;
    }

    /// <summary>
    /// Extends an existing source override's ping and held serial so it stays alive until the matching place/drop/give settles.
    /// </summary>
    void ExtendSource(ItemOwner from, uint ping, long now, long heldSerial)
    {
        if (from.Holder == ItemHolder.Character && _characters.TryGetValue(from.Character, out var c))
            _characters[from.Character] = c with { Ping = ping, SentAt = now, HeldSerial = heldSerial };
        else if (from.Holder == ItemHolder.Site && _storages.TryGetValue(from.Site, out var s))
            _storages[from.Site] = s with { Ping = ping, SentAt = now, HeldSerial = heldSerial };
    }

    /// <summary>
    /// Finds the item matching <paramref name="token"/> in <paramref name="view"/> (checking index first, then scanning by cell and identity).
    /// </summary>
    static (int ListIndex, InventoryItemView Item)? FindItem(InventoryView view, InventoryItemToken token, bool checkSection = true)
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
    static (int ListIndex, InventoryItemView Item)? FindByIndex(InventoryView view, int index)
    {
        for (int i = 0; i < view.Items.Count; i++)
        {
            if (view.Items[i].Index == index) return (i, view.Items[i]);
        }

        return null;
    }

    /// <summary>
    /// Removes <paramref name="count"/> units (0 or &gt;= quantity: the whole stack) from item <paramref name="listIndex"/> of
    /// <paramref name="view"/>, shifting higher <see cref="InventoryItemView.Index"/> values down when the stack is removed.
    /// </summary>
    static InventoryView RemoveUnits(InventoryView view, int listIndex, int count, out InventoryItemView taken)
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

        return view with { Items = items };
    }

    /// <summary>
    /// Places <paramref name="item"/> at an explicit cell (<paramref name="x"/>, <paramref name="y"/>) of <paramref name="section"/> in
    /// <paramref name="view"/> if the cell is free or merges cleanly onto one matching stack; null otherwise (e.g. a swap or blocked cell).
    /// </summary>
    static InventoryView? PlaceAt(InventoryView view, string section, InventoryItemView item, int stackLimit, int x, int y)
    {
        if (item.Rotated && !InventoryCommands.IsGridSection(section))
            item = item with { Width = item.Height, Height = item.Width, Rotated = false };

        var (gw, gh) = SectionBounds(view, section);
        bool singleSlot = gw == 0 && gh == 0;
        if (!singleSlot && (x < 0 || y < 0 || x + item.Width > gw || y + item.Height > gh)) return null;

        int overlapIdx = -1;
        for (int i = 0; i < view.Items.Count; i++)
        {
            var o = view.Items[i];
            if (o.Section != section) continue;

            bool hits = singleSlot || (x < o.X + o.Width && o.X < x + item.Width && y < o.Y + o.Height && o.Y < y + item.Height);
            if (!hits) continue;
            if (overlapIdx >= 0) return null;
            overlapIdx = i;
        }

        var items = new List<InventoryItemView>(view.Items.Count + 1);
        items.AddRange(view.Items);
        if (overlapIdx >= 0)
        {
            var existing = items[overlapIdx];
            if (!CanStack(existing, item, stackLimit) || existing.Quantity + item.Quantity > stackLimit) return null;

            items[overlapIdx] = existing with { Quantity = existing.Quantity + item.Quantity };
            return view with { Items = items };
        }

        items.Add(item with { Index = NextIndex(items), Section = section, X = singleSlot ? 0 : x, Y = singleSlot ? 0 : y });
        return view with { Items = items };
    }

    /// <summary>
    /// Adds <paramref name="item"/> into a character's inventory (bag first when <paramref name="bagFirst"/>, then main grid), returning units moved.
    /// </summary>
    int AddAutoToCharacter(InventoryView view, WorldSnapshot shown, ItemOwner owner, InventoryItemView item, bool bagFirst, out InventoryView updated)
    {
        updated = view;
        int total = 0;
        var remaining = item;
        var rec = RecordOf(item.Record);

        // If the item might auto-equip into an empty slot on the server, skip guessing unless bagFirst takes it first.
        bool mayEquip = rec is not null && CanAutoEquip(rec) && !(bagFirst && view.BagWidth > 0 && item.BagItems < 0);
        if (mayEquip) return 0;

        if (bagFirst && view.BagWidth > 0 && item.BagItems < 0)
        {
            int bagLimit = StackLimitOf(remaining, shown, owner, "backpack_content");
            int inBag = AddAuto(updated, "backpack_content", remaining, bagLimit, out updated);
            total += inBag;
            if (inBag >= remaining.Quantity) return total;
            remaining = remaining with { Quantity = remaining.Quantity - inBag };
        }

        int mainLimit = StackLimitOf(remaining, shown, owner, "main");
        total += AddAuto(updated, "main", remaining, mainLimit, out updated);
        return total;
    }

    /// <summary>
    /// Adds as many units of <paramref name="item"/> as fit into <paramref name="section"/> of <paramref name="view"/> (merging onto existing
    /// stacks first, then placing at top-left free cells), returning the number of units placed.
    /// </summary>
    static int AddAuto(InventoryView view, string section, InventoryItemView item, int stackLimit, out InventoryView updated)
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

    /// <summary>
    /// The cell dimensions of <paramref name="section"/> in <paramref name="view"/> ((0, 0) for single-slot sections).
    /// </summary>
    static (int Width, int Height) SectionBounds(InventoryView view, string section) => section switch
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
    static bool IsFree(List<InventoryItemView> items, string section, int x, int y, int w, int h, int gw, int gh)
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
    static bool FindFirstFree(List<InventoryItemView> items, string section, int w, int h, int gw, int gh, out int fx, out int fy)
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
    /// Next available snapshot index for an appended item in <paramref name="items"/>.
    /// </summary>
    static int NextIndex(List<InventoryItemView> items)
    {
        int next = 0;
        for (int i = 0; i < items.Count; i++)
            if (items[i].Index >= next) next = items[i].Index + 1;

        return next;
    }

    /// <summary>
    /// Whether <paramref name="incoming"/> can stack onto <paramref name="existing"/> under <paramref name="limit"/>.
    /// </summary>
    static bool CanStack(InventoryItemView existing, InventoryItemView incoming, int limit) =>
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

    #endregion

    #region Record Info

    /// <summary>
    /// Looks up <paramref name="recordId"/> in the loaded database, or null when unavailable.
    /// </summary>
    GameRecord? RecordOf(string recordId) => string.IsNullOrEmpty(recordId) ? null : Database?.Invoke()?.Find(recordId);

    /// <summary>
    /// Whether <paramref name="rec"/> is money (turns into cats when taken by a player).
    /// </summary>
    static bool IsMoney(GameRecord? rec) => rec is { Type: FcsRecordType.Item } && rec.GetInt("item function") == PlayerSystem.MoneyFunction;

    /// <summary>
    /// Whether <paramref name="rec"/> is a blueprint.
    /// </summary>
    static bool IsBlueprint(GameRecord? rec) => rec?.Type == FcsRecordType.Blueprint;

    /// <summary>
    /// Whether <paramref name="rec"/> is wearable gear, a weapon, or a backpack that a right click may auto-equip.
    /// </summary>
    static bool CanAutoEquip(GameRecord rec) => rec.Type is FcsRecordType.Weapon or FcsRecordType.Armour or FcsRecordType.Crossbow
        or FcsRecordType.Container;

    /// <summary>
    /// Stack limit of <paramref name="item"/> inside <paramref name="owner"/>'s <paramref name="section"/>.
    /// </summary>
    int StackLimitOf(InventoryItemView item, WorldSnapshot shown, ItemOwner owner, string section)
    {
        var rec = RecordOf(item.Record);
        if (rec is null) return Math.Max(1, item.Quantity);
        if (InventoryCommands.NeverStacks(rec.Type)) return 1;

        int start = ItemInfo.StackLimitOf(rec);
        if (section == "backpack_content" && owner.Holder == ItemHolder.Character)
        {
            var bagItem = GridOf(shown, owner)?.Items.FirstOrDefault(i => i.Section == "backpack_attach");
            var bagRec = bagItem is null ? null : RecordOf(bagItem.Record);
            if (bagRec is { Type: FcsRecordType.Container })
            {
                return ItemInfo.StackLimitIn(start, bagRec.GetInt("stackable bonus minimum", 1), bagRec.GetFloat("stackable bonus mult", 1));
            }
        }
        else if (owner.Holder == ItemHolder.Site)
        {
            var machine = shown.Machines.FirstOrDefault(m => m.Site == owner.Site);
            var siteRec = machine is null ? null : RecordOf(machine.Record);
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

    #endregion
}
