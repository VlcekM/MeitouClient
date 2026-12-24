using System.Diagnostics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Trading;
using static Meitou.Game.Host.Replica.InventoryGridHelper;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Local echo of inventory, machine-slot, container, dye, and trade actions on a replica (docs/replication.md "Responsiveness"): drag lifts,
/// placements, swaps, stack combines, returns, drops, gives, right-click quick moves and auto-equip, machine input/output/storage transfers,
/// looting, in-place rotation, arrange buttons, shop buys/sells, trade/container closes, item dye toggles, and blueprint/map reads update the shown
/// snapshot on the next render frame. Each predicted grid or trade view is stored as an absolute override so replaying over a server snapshot that
/// already applied the move never double-applies or flickers.
/// </summary>
sealed class InventoryEcho
{
    #region Pending

    /// <summary>
    /// A predicted inventory grid override for one character or storage site, settling on its ping tick, its held serial, or a timeout.
    /// </summary>
    sealed record GridOverride(InventoryView Grid, uint Ping, long SentAt, long HeldSerial);

    /// <summary>
    /// Predicted machine recipe inputs, output, and crafting bench finished items for one site.
    /// </summary>
    sealed record MachineSlotsOverride(IReadOnlyList<MachineSlotView> Inputs, MachineSlotView? Output, IReadOnlyList<InventoryItemView>? Done,
        uint Ping, long SentAt, long HeldSerial);

    /// <summary>
    /// Predicted open-trade state (null <see cref="Trade"/> predicts <see cref="CloseTrade"/>) and updated player cats.
    /// </summary>
    sealed record TradeOverride(TradeView? Trade, long? PlayerMoney, uint Ping, long SentAt, long HeldSerial);

    /// <summary>
    /// Predicted <see cref="CloseContainer"/> override for a container site.
    /// </summary>
    sealed record ContainerCloseOverride(string Site, uint Ping, long SentAt);

    /// <summary>
    /// The item currently lifted by a local <see cref="LiftItem"/> or swapped onto the cursor by <see cref="PlaceHeld"/>.
    /// </summary>
    sealed record HeldGhost(InventoryItemView Item, ItemOwner From, string OriginalSection, int OriginalX, int OriginalY, bool OriginalRotated,
        TradeItemView? TradeItem = null);

    /// <summary>
    /// Pending predicted character grids by character id.
    /// </summary>
    readonly Dictionary<CharacterId, GridOverride> _characters = [];

    /// <summary>
    /// Pending predicted machine/container storage grids by site key.
    /// </summary>
    readonly Dictionary<string, GridOverride> _storages = new(StringComparer.Ordinal);

    /// <summary>
    /// Pending predicted machine input/output/craft-done slots by site key.
    /// </summary>
    readonly Dictionary<string, MachineSlotsOverride> _machineSlots = new(StringComparer.Ordinal);

    /// <summary>
    /// Pending predicted trade state (buy, sell, drag trade, arrange stock, or close trade).
    /// </summary>
    TradeOverride? _trade;

    /// <summary>
    /// Pending predicted container close override.
    /// </summary>
    ContainerCloseOverride? _containerClosed;

    /// <summary>
    /// The item currently held on the cursor locally (null when none is held or the lift was not echoed).
    /// </summary>
    HeldGhost? _held;

    /// <summary>
    /// Optional game database accessor for stack limits, attach slots, race limits, and item types.
    /// </summary>
    public Func<GameDatabase?>? Database { get; set; }

    /// <summary>
    /// The item left on the cursor by the most recent <see cref="PlaceHeld"/> (swap or stack-limit remainder), or null when the cursor cleared.
    /// </summary>
    public HeldItemView? PredictedHeld { get; private set; }

    /// <summary>
    /// Whether any inventory, machine-slot, container, or trade override is active.
    /// </summary>
    public bool Active => _characters.Count > 0 || _storages.Count > 0 || _machineSlots.Count > 0 || _trade is not null
        || _containerClosed is not null;

    /// <summary>
    /// Whether <paramref name="command"/> is an inventory or trade command this echo can predict locally.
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
        or RotateItem
        or ArrangeInventory
        or ArrangeMachine
        or ArrangeStock
        or BuyItem
        or SellItem
        or CloseTrade
        or CloseContainer
        or SetItemDye
        or ReadBlueprint
        or ReadMapItem;

    /// <summary>
    /// Applies <paramref name="command"/> against the currently shown snapshot <paramref name="shown"/> and records the resulting overrides.
    /// Returns whether at least one override was updated.
    /// </summary>
    public bool Add(SimCommand command, uint ping, WorldSnapshot shown)
    {
        PredictedHeld = null;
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
            ArrangeInventory arrange => ApplyArrangeInventory(arrange, ping, now, shown),
            ArrangeMachine arrange => ApplyArrangeMachine(arrange, ping, now, shown),
            ArrangeStock => ApplyArrangeStock(ping, now, shown),
            BuyItem buy => ApplyBuyItem(buy, ping, now, shown),
            SellItem sell => ApplySellItem(sell, ping, now, shown),
            CloseTrade => ApplyCloseTrade(ping, now, shown),
            CloseContainer => ApplyCloseContainer(ping, now, shown),
            SetItemDye dye => ApplySetItemDye(dye, ping, now, shown),
            ReadBlueprint read => ApplyReadBlueprint(read, ping, now, shown),
            ReadMapItem map => ApplyReadMapItem(map, ping, now, shown),
            _ => false,
        };
    }

    /// <summary>
    /// Drops overrides whose server snapshot has caught up (by <paramref name="serverHeldSerial"/>, <paramref name="serverTick"/> past the ping's
    /// answered tick, or <paramref name="timeoutSeconds"/>). Returns whether any override was removed.
    /// </summary>
    public bool Settle(long serverTick, long serverHeldSerial, ReplicaPings pings, double timeoutSeconds)
    {
        bool changed = SettleDictionary(_characters, serverTick, serverHeldSerial, pings, timeoutSeconds);
        changed |= SettleDictionary(_storages, serverTick, serverHeldSerial, pings, timeoutSeconds);
        changed |= SettleMachineSlots(serverTick, serverHeldSerial, pings, timeoutSeconds);

        if (_trade is { } trade && Settled(trade.Ping, trade.SentAt, trade.HeldSerial, serverTick, serverHeldSerial, pings, timeoutSeconds))
        {
            _trade = null;
            changed = true;
        }

        if (_containerClosed is { } closed && SeatEcho.Applied(closed.Ping, closed.SentAt, serverTick, pings, timeoutSeconds))
        {
            _containerClosed = null;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Clears all pending inventory and trade overrides (new world or resync).
    /// </summary>
    public void Clear()
    {
        _characters.Clear();
        _storages.Clear();
        _machineSlots.Clear();
        _trade = null;
        _containerClosed = null;
        _held = null;
        PredictedHeld = null;
    }

    /// <summary>
    /// Removes settled entries from a keyed <see cref="GridOverride"/> map.
    /// </summary>
    static bool SettleDictionary<TKey>(Dictionary<TKey, GridOverride> map, long serverTick, long serverHeldSerial, ReplicaPings pings,
        double timeoutSeconds) where TKey : notnull
    {
        if (map.Count == 0) return false;

        List<TKey>? done = null;
        foreach (var (key, over) in map)
        {
            if (!Settled(over.Ping, over.SentAt, over.HeldSerial, serverTick, serverHeldSerial, pings, timeoutSeconds)) continue;

            done ??= [];
            done.Add(key);
        }

        if (done is null) return false;

        foreach (var key in done) map.Remove(key);
        return true;
    }

    /// <summary>
    /// Removes settled entries from <see cref="_machineSlots"/>.
    /// </summary>
    bool SettleMachineSlots(long serverTick, long serverHeldSerial, ReplicaPings pings, double timeoutSeconds)
    {
        if (_machineSlots.Count == 0) return false;

        List<string>? done = null;
        foreach (var (site, over) in _machineSlots)
        {
            if (!Settled(over.Ping, over.SentAt, over.HeldSerial, serverTick, serverHeldSerial, pings, timeoutSeconds)) continue;

            done ??= [];
            done.Add(site);
        }

        if (done is null) return false;

        foreach (var site in done) _machineSlots.Remove(site);
        return true;
    }

    /// <summary>
    /// Whether an override has been acknowledged by the server or timed out.
    /// </summary>
    static bool Settled(uint ping, long sentAt, long heldSerial, long serverTick, long serverHeldSerial, ReplicaPings pings,
        double timeoutSeconds) =>
        heldSerial > 0 && serverHeldSerial >= heldSerial
        || SeatEcho.Applied(ping, sentAt, serverTick, pings, timeoutSeconds);

    #endregion

    #region Showing

    /// <summary>
    /// Patches <paramref name="snapshot"/> with any pending character, storage, machine-slot, container-close, or trade overrides, returning
    /// <paramref name="snapshot"/> unchanged when none apply.
    /// </summary>
    public WorldSnapshot Apply(WorldSnapshot snapshot)
    {
        if (!Active) return snapshot;

        var chars = PatchCharacters(snapshot);
        var machines = PatchMachines(snapshot);

        bool closeContainer = _containerClosed is { } closed && snapshot.OpenContainer == closed.Site;
        var openContainer = closeContainer ? null : snapshot.OpenContainer;
        var containerOpener = closeContainer ? CharacterId.None : snapshot.ContainerOpener;

        bool hasTrade = _trade is not null;
        var trade = hasTrade ? _trade!.Trade : snapshot.Trade;
        var viewer = _trade?.PlayerMoney is { } money && snapshot.Viewer.Money != money
            ? snapshot.Viewer with { Money = money }
            : snapshot.Viewer;

        if (chars is null && machines is null && !closeContainer && !hasTrade && ReferenceEquals(viewer, snapshot.Viewer))
            return snapshot;

        return snapshot with
        {
            Characters = chars ?? snapshot.Characters,
            Machines = machines ?? snapshot.Machines,
            OpenContainer = openContainer,
            ContainerOpener = containerOpener,
            Trade = trade,
            Viewer = viewer,
        };
    }

    /// <summary>
    /// Applies pending character grid overrides to <paramref name="snapshot"/>.
    /// </summary>
    CharacterSnapshot[]? PatchCharacters(WorldSnapshot snapshot)
    {
        if (_characters.Count == 0) return null;

        CharacterSnapshot[]? chars = null;
        for (int i = 0; i < snapshot.Characters.Count; i++)
        {
            var c = snapshot.Characters[i];
            if (!_characters.TryGetValue(c.Id, out var over) || ReferenceEquals(c.ItemGrid, over.Grid)) continue;

            chars ??= [.. snapshot.Characters];
            var copy = c.Copy();
            copy.ItemGrid = over.Grid;
            chars[i] = copy;
        }

        return chars;
    }

    /// <summary>
    /// Applies pending storage grid, machine input/output/craft-done slot, and container-close overrides to <paramref name="snapshot"/>.
    /// </summary>
    IReadOnlyList<MachineSnapshot>? PatchMachines(WorldSnapshot snapshot)
    {
        if (_storages.Count == 0 && _machineSlots.Count == 0 && _containerClosed is null) return null;

        List<MachineSnapshot>? list = null;
        for (int i = 0; i < snapshot.Machines.Count; i++)
        {
            var m = snapshot.Machines[i];
            if (_containerClosed is { } closed && m.IsContainer && m.Site == closed.Site)
            {
                list ??= [.. snapshot.Machines.Take(i)];
                continue;
            }

            var updated = PatchMachine(m);
            if (!ReferenceEquals(updated, m)) list ??= [.. snapshot.Machines.Take(i)];

            list?.Add(updated);
        }

        return list;
    }

    /// <summary>
    /// Applies pending storage and slot overrides onto a single machine snapshot (preserving any <see cref="CraftView.Queue"/> overrides from
    /// <see cref="ProductionEcho"/>).
    /// </summary>
    MachineSnapshot PatchMachine(MachineSnapshot m)
    {
        var updated = m;
        if (_storages.TryGetValue(m.Site, out var storage) && !ReferenceEquals(updated.Storage, storage.Grid))
            updated = updated with { Storage = storage.Grid };

        if (_machineSlots.TryGetValue(m.Site, out var slots))
        {
            var craft = updated.Craft;
            if (craft is not null && slots.Done is not null && !ReferenceEquals(craft.Done, slots.Done))
                craft = craft with { Done = slots.Done };

            updated = updated with { Inputs = slots.Inputs, Output = slots.Output, Craft = craft };
        }

        return updated;
    }

    #endregion

    #region Held Commands

    /// <summary>
    /// Echoes lifting an item out of a character window, shop stock, storage/container grid, or machine input/output/crafted slot.
    /// </summary>
    bool ApplyLift(LiftItem lift, uint ping, long now, WorldSnapshot shown)
    {
        _held = null;
        if (lift.From.Holder == ItemHolder.Stock) return ApplyLiftFromStock(lift, ping, now, shown);
        if (lift.From.Holder == ItemHolder.Site && lift.Item.Section != "main") return ApplyLiftFromMachineSlot(lift, ping, now, shown);

        var source = GridOf(shown, lift.From);
        if (source is null) return false;

        bool checkSection = lift.From.Holder == ItemHolder.Character;
        if (FindItem(source, lift.Item, checkSection) is not var (idx, item) || item.Lock is not null) return false;

        TradeItemView? tradeItem = null;
        if (lift.From.Holder == ItemHolder.Character && shown.Trade is { } trade
            && trade.GoodsOf.TryGetValue(lift.From.Character, out var goods)
            && FindTradeItem(goods, lift.Item) is var (_, matched))
        {
            tradeItem = matched;
        }

        var updated = RemoveUnits(source, idx, lift.Count, out var taken);
        _held = new HeldGhost(taken, lift.From, item.Section, item.X, item.Y, item.Rotated, tradeItem);
        SetGrid(lift.From, updated, ping, now, lift.Serial);
        return true;
    }

    /// <summary>
    /// Echoes lifting an item out of the open trade's stock onto the cursor.
    /// </summary>
    bool ApplyLiftFromStock(LiftItem lift, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Trade is not { } trade || FindTradeItem(trade.Stock, lift.Item, checkSection: false) is not var (idx, stockItem))
            return false;

        int n = lift.Count <= 0 || lift.Count >= stockItem.Quantity ? stockItem.Quantity : lift.Count;
        var nextStock = RemoveTradeUnits(trade.Stock, idx, n);
        var invItem = ToInventoryView(stockItem, n);
        var liftedTrade = stockItem with { Quantity = n, Price = stockItem.UnitPrice * n };
        _held = new HeldGhost(invItem, ItemOwner.Stock, "main", stockItem.X, stockItem.Y, stockItem.Rotated, liftedTrade);
        _trade = new TradeOverride(trade with { Stock = nextStock, Held = liftedTrade }, null, ping, now, lift.Serial);
        return true;
    }

    /// <summary>
    /// Echoes lifting an item out of a machine's <c>in1</c>, <c>in2</c>, or <c>out</c> slot (including crafting bench <see cref="CraftView.Done"/>).
    /// </summary>
    bool ApplyLiftFromMachineSlot(LiftItem lift, uint ping, long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == lift.From.Site);
        if (machine is null) return false;

        var t = lift.Item;
        if (t.Section == "out" && machine.Craft is { } craft)
        {
            if (t.Index < 0 || t.Index >= craft.Done.Count || craft.Done[t.Index].Record != t.Record) return false;

            var item = craft.Done[t.Index];
            int n = Math.Clamp(lift.Count <= 0 ? item.Quantity : lift.Count, 1, item.Quantity);
            var done = new List<InventoryItemView>(craft.Done);
            if (n >= item.Quantity) done.RemoveAt(t.Index);
            else done[t.Index] = item with { Quantity = item.Quantity - n };

            var taken = item with { Quantity = n };
            _held = new HeldGhost(taken, lift.From, "out", t.Index, 0, false);
            _machineSlots[machine.Site] = new MachineSlotsOverride(machine.Inputs, machine.Output, done, ping, now, lift.Serial);
            return true;
        }

        if (t.Section == "out" && machine.Output is { } output && output.Count > 0 && output.Item == t.Record)
        {
            int n = Math.Clamp(lift.Count <= 0 ? output.Count : lift.Count, 1, output.Count);
            var taken = SlotItemView(output, n);
            var nextOut = DecrementSlot(output, n);
            _held = new HeldGhost(taken, lift.From, "out", 0, 0, false);
            _machineSlots[machine.Site] = new MachineSlotsOverride(machine.Inputs, nextOut, machine.Craft?.Done, ping, now, lift.Serial);
            return true;
        }

        int k = InputSlotIndex(t.Section);
        if (k < 0 || k >= machine.Inputs.Count) return false;

        var input = machine.Inputs[k];
        if (input.Stray is { } stray && stray.Item == t.Record && stray.Count > 0)
        {
            int n = Math.Clamp(lift.Count <= 0 ? stray.Count : lift.Count, 1, stray.Count);
            var taken = StrayItemView(stray, n);
            MachineStrayView? nextStray = n >= stray.Count ? null
                : stray with { Count = stray.Count - n, Held = stray.Held is { } sh ? sh with { Quantity = stray.Count - n } : null };
            var inputs = new List<MachineSlotView>(machine.Inputs);
            inputs[k] = input with { Stray = nextStray };
            _held = new HeldGhost(taken, lift.From, t.Section, 0, 0, false);
            _machineSlots[machine.Site] = new MachineSlotsOverride(inputs, machine.Output, machine.Craft?.Done, ping, now, lift.Serial);
            return true;
        }

        if (input.Count <= 0 || input.Item != t.Record) return false;

        int takeCount = Math.Clamp(lift.Count <= 0 ? input.Count : lift.Count, 1, input.Count);
        var takenInput = SlotItemView(input, takeCount);
        var updatedInputs = new List<MachineSlotView>(machine.Inputs);
        updatedInputs[k] = DecrementSlot(input, takeCount);
        _held = new HeldGhost(takenInput, lift.From, t.Section, 0, 0, false);
        _machineSlots[machine.Site] = new MachineSlotsOverride(updatedInputs, machine.Output, machine.Craft?.Done, ping, now, lift.Serial);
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
    /// Echoes placing the lifted item into a character grid, equipment/limb slot, storage grid, machine input slot, or trade stock (including
    /// single-item swaps and stack-limit remainders kept on the cursor).
    /// </summary>
    bool ApplyPlace(PlaceHeld place, uint ping, long now, WorldSnapshot shown)
    {
        var ghost = _held;
        _held = null;
        if (ghost is null) return false;

        if (place.Into.Holder == ItemHolder.Site && place.Section != "main")
            return ApplyPlaceInMachineSlot(ghost, place, ping, now, shown);

        bool buy = ghost.From.Holder == ItemHolder.Stock && place.Into.Holder != ItemHolder.Stock;
        bool sell = ghost.From.Holder != ItemHolder.Stock && place.Into.Holder == ItemHolder.Stock;
        if (buy) return ApplyDragBuy(ghost, place, ping, now, shown);
        if (sell) return ApplyDragSell(ghost, place, ping, now, shown);
        if (place.Into.Holder == ItemHolder.Stock) return false;

        var db = Database?.Invoke();
        if (!CanPlaceInSection(shown, place.Into, place.Section, ghost.Item, db)) return false;

        var target = GridOf(shown, place.Into);
        if (target is null) return false;

        int limit = StackLimitOf(ghost.Item, shown, place.Into, place.Section, db);
        var bagRec = db is null ? null : db.Find(ghost.Item.Record);
        if (PlaceAt(target, place.Section, ghost.Item, limit, place.X, place.Y, allowSwap: true, bagRec) is not { } result)
            return false;

        ExtendSource(ghost.From, ping, now, place.Serial);
        SetGrid(place.Into, result.Grid, ping, now, place.Serial);

        if (result.Displaced is { } displaced)
        {
            _held = new HeldGhost(displaced, place.Into, displaced.Section, displaced.X, displaced.Y, displaced.Rotated);
            PredictedHeld = ToHeldView(displaced, place.Into, db);
        }
        else if (result.Remainder is { } remainder)
        {
            _held = ghost with { Item = remainder };
            PredictedHeld = ToHeldView(remainder, ghost.From, db);
        }

        return true;
    }

    /// <summary>
    /// Echoes placing the lifted item into a machine's <c>in1</c> or <c>in2</c> input slot.
    /// </summary>
    bool ApplyPlaceInMachineSlot(HeldGhost ghost, PlaceHeld place, uint ping, long now, WorldSnapshot shown)
    {
        if (ghost.From.Holder == ItemHolder.Stock) return false;

        int k = InputSlotIndex(place.Section);
        var machine = shown.Machines.FirstOrDefault(m => m.Site == place.Into.Site);
        if (machine is null || k < 0 || k >= machine.Inputs.Count) return false;

        var input = machine.Inputs[k];
        if (input.Idle || input.Item != ghost.Item.Record) return false;

        int room = input.Capacity - input.Count;
        int n = Math.Min(room, ghost.Item.Quantity);
        if (n <= 0) return false;

        var inputs = new List<MachineSlotView>(machine.Inputs);
        inputs[k] = IncrementSlot(input, n, ghost.Item);
        ExtendSource(ghost.From, ping, now, place.Serial);
        _machineSlots[machine.Site] = new MachineSlotsOverride(inputs, machine.Output, machine.Craft?.Done, ping, now, place.Serial);

        if (n < ghost.Item.Quantity)
        {
            var remainder = ghost.Item with { Quantity = ghost.Item.Quantity - n };
            _held = ghost with { Item = remainder };
            PredictedHeld = ToHeldView(remainder, ghost.From, Database?.Invoke());
        }

        return true;
    }

    /// <summary>
    /// Echoes dragging a stock item onto a character's inventory (purchase).
    /// </summary>
    bool ApplyDragBuy(HeldGhost ghost, PlaceHeld place, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Trade is not { } trade || place.Into.Holder != ItemHolder.Character || ghost.TradeItem is not { } stockItem)
            return false;

        var db = Database?.Invoke();
        if (!CanPlaceInSection(shown, place.Into, place.Section, ghost.Item, db)) return false;

        var target = GridOf(shown, place.Into);
        if (target is null) return false;

        int maxAfford = stockItem.UnitPrice <= 0 ? ghost.Item.Quantity : (int)Math.Min(ghost.Item.Quantity, trade.PlayerMoney / stockItem.UnitPrice);
        if (maxAfford <= 0) return false;

        int limit = StackLimitOf(ghost.Item, shown, place.Into, place.Section, db);
        var buying = ghost.Item with { Quantity = maxAfford };
        var bagRec = db is null ? null : db.Find(ghost.Item.Record);
        if (PlaceAt(target, place.Section, buying, limit, place.X, place.Y, allowSwap: false, bagRec) is not { Placed: > 0 } result)
            return false;

        long cost = stockItem.UnitPrice * result.Placed;
        long nextPlayerMoney = trade.PlayerMoney - cost;
        long nextShopMoney = trade.ShopMoney + cost;
        int leftover = ghost.Item.Quantity - result.Placed;

        var nextTrade = trade with
        {
            PlayerMoney = nextPlayerMoney,
            ShopMoney = nextShopMoney,
            Held = leftover > 0 ? stockItem with { Quantity = leftover, Price = stockItem.UnitPrice * leftover } : null,
        };
        SetGrid(place.Into, result.Grid, ping, now, place.Serial);
        _trade = new TradeOverride(nextTrade, nextPlayerMoney, ping, now, place.Serial);

        if (leftover > 0)
        {
            var rem = ghost.Item with { Quantity = leftover };
            _held = ghost with { Item = rem, TradeItem = nextTrade.Held };
            PredictedHeld = ToHeldView(rem, ItemOwner.Stock, db);
        }

        return true;
    }

    /// <summary>
    /// Echoes dragging a character's item onto the shop stock (sale), skipping stolen fence-roll and blocked illegal items.
    /// </summary>
    bool ApplyDragSell(HeldGhost ghost, PlaceHeld place, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Trade is not { } trade || place.Section != "main" || ghost.TradeItem is not { } goodsItem) return false;
        if (goodsItem.FenceOdds is not null || goodsItem.FenceChance is not null) return false;
        if (goodsItem.Illegal && !trade.BuysIllegal) return false;
        if (goodsItem.Stolen && !trade.BuysStolen) return false;
        if (ghost.Item.BagItems > 0) return false;

        int maxAfford = goodsItem.UnitPrice <= 0 ? ghost.Item.Quantity : (int)Math.Min(ghost.Item.Quantity, trade.ShopMoney / goodsItem.UnitPrice);
        if (maxAfford <= 0) return false;

        var db = Database?.Invoke();
        int limit = StockStackLimitOf(ghost.Item.Record, maxAfford, db);
        if (!TryAddToStock(trade, goodsItem, maxAfford, limit, place.X, place.Y, out var nextStock, out int nextHeight, out int placed))
            return false;

        long revenue = goodsItem.UnitPrice * placed;
        long nextPlayerMoney = trade.PlayerMoney + revenue;
        long nextShopMoney = trade.ShopMoney - revenue;
        var nextTrade = UpdateGoodsAfterSell(trade, ghost.From.Character, goodsItem, placed) with
        {
            Stock = nextStock,
            StockHeight = nextHeight,
            PlayerMoney = nextPlayerMoney,
            ShopMoney = nextShopMoney,
            Held = null,
        };

        ExtendSource(ghost.From, ping, now, place.Serial);
        _trade = new TradeOverride(nextTrade, nextPlayerMoney, ping, now, place.Serial);

        if (placed < ghost.Item.Quantity)
        {
            var rem = ghost.Item with { Quantity = ghost.Item.Quantity - placed };
            _held = ghost with { Item = rem };
            PredictedHeld = ToHeldView(rem, ghost.From, db);
        }

        return true;
    }

    /// <summary>
    /// Echoes returning the lifted item back to its original cell, shop stock, or machine slot.
    /// </summary>
    bool ApplyReturn(ReturnHeld ret, uint ping, long now, WorldSnapshot shown)
    {
        var ghost = _held;
        _held = null;
        if (ghost is null) return false;

        if (ghost.From.Holder == ItemHolder.Stock) return ApplyReturnToStock(ghost, ret, ping, now, shown);
        if (ghost.From.Holder == ItemHolder.Site && ghost.OriginalSection != "main")
            return ApplyReturnToMachineSlot(ghost, ret, ping, now, shown);

        var source = GridOf(shown, ghost.From);
        if (source is null) return false;

        var item = ghost.Item;
        if (item.Rotated != ghost.OriginalRotated)
            item = item with { Width = item.Height, Height = item.Width, Rotated = ghost.OriginalRotated };

        var db = Database?.Invoke();
        int limit = StackLimitOf(item, shown, ghost.From, ghost.OriginalSection, db);
        var bagRec = db is null ? null : db.Find(item.Record);
        if (PlaceAt(source, ghost.OriginalSection, item, limit, ghost.OriginalX, ghost.OriginalY, allowSwap: false, bagRec) is not { } result)
            return false;

        SetGrid(ghost.From, result.Grid, ping, now, ret.Serial);
        return true;
    }

    /// <summary>
    /// Restores a lifted stock item back to the open trade's stock.
    /// </summary>
    bool ApplyReturnToStock(HeldGhost ghost, ReturnHeld ret, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Trade is not { } trade || ghost.TradeItem is not { } stockItem) return false;

        var db = Database?.Invoke();
        int limit = StockStackLimitOf(ghost.Item.Record, ghost.Item.Quantity, db);
        if (!TryAddToStock(trade, stockItem, ghost.Item.Quantity, limit, ghost.OriginalX, ghost.OriginalY, out var nextStock, out int nextHeight, out _))
            return false;

        _trade = new TradeOverride(trade with { Stock = nextStock, StockHeight = nextHeight, Held = null }, null, ping, now, ret.Serial);
        return true;
    }

    /// <summary>
    /// Restores a lifted machine-slot item back to its input, output, or crafting output list.
    /// </summary>
    bool ApplyReturnToMachineSlot(HeldGhost ghost, ReturnHeld ret, uint ping, long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == ghost.From.Site);
        if (machine is null) return false;

        if (ghost.OriginalSection == "out" && machine.Craft is { } craft)
        {
            var done = new List<InventoryItemView>(craft.Done);
            int at = Math.Clamp(ghost.OriginalX, 0, done.Count);
            done.Insert(at, ghost.Item);
            _machineSlots[machine.Site] = new MachineSlotsOverride(machine.Inputs, machine.Output, done, ping, now, ret.Serial);
            return true;
        }

        if (ghost.OriginalSection == "out" && machine.Output is { } output)
        {
            var nextOut = IncrementSlot(output, ghost.Item.Quantity, ghost.Item);
            _machineSlots[machine.Site] = new MachineSlotsOverride(machine.Inputs, nextOut, machine.Craft?.Done, ping, now, ret.Serial);
            return true;
        }

        int k = InputSlotIndex(ghost.OriginalSection);
        if (k < 0 || k >= machine.Inputs.Count) return false;

        var input = machine.Inputs[k];
        var inputs = new List<MachineSlotView>(machine.Inputs);
        inputs[k] = IncrementSlot(input, ghost.Item.Quantity, ghost.Item);
        _machineSlots[machine.Site] = new MachineSlotsOverride(inputs, machine.Output, machine.Craft?.Done, ping, now, ret.Serial);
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

        var db = Database?.Invoke();
        var rec = RecordOf(ghost.Item.Record);
        if (IsMoney(rec)) return true;

        if (AddAutoToCharacter(receiver, shown, receiverOwner, ghost.Item, bagFirst: false, tryEquip: true, db, out var updated) > 0)
            SetGrid(receiverOwner, updated, ping, now, give.Serial);

        return true;
    }

    #endregion

    #region Quick Moves & Machine Transfers

    /// <summary>
    /// Echoes moving an item from a character into a machine's storage grid (<c>Slot &lt; 0</c>) or input slot (<c>Slot &gt;= 0</c>).
    /// </summary>
    bool ApplyPutInMachine(PutInMachine put, uint ping, long now, WorldSnapshot shown)
    {
        var srcOwner = ItemOwner.Of(put.Character);
        var src = GridOf(shown, srcOwner);
        if (src is null) return false;

        if (FindItem(src, put.Item) is not var (idx, item) || item.Lock is not null) return false;
        if (!InventoryCommands.IsMovableSection(item.Section) || item.BagItems > 0) return false;

        var rec = RecordOf(item.Record);
        if (IsBlueprint(rec) || rec?.Type == FcsRecordType.LimbReplacement) return false;

        int want = put.Count <= 0 ? item.Quantity : Math.Min(put.Count, item.Quantity);
        if (put.Slot >= 0) return ApplyPutInMachineInput(put, srcOwner, src, idx, item, want, ping, now, shown);

        var dstOwner = ItemOwner.AtSite(put.Site);
        var dst = GridOf(shown, dstOwner);
        if (dst is null) return false;

        var db = Database?.Invoke();
        if (!CanPlaceInSection(shown, dstOwner, "main", item, db)) return false;

        int limit = StackLimitOf(item, shown, dstOwner, "main", db);
        InventoryView updatedDst;
        int moved;
        if (put.X >= 0)
        {
            if (PlaceAt(dst, "main", item with { Quantity = want }, limit, put.X, put.Y, allowSwap: false) is not { Placed: > 0 } placed)
                return false;
            (updatedDst, moved) = (placed.Grid, placed.Placed);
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
    /// Echoes putting units of an item from a character into a machine's recipe input slot <see cref="PutInMachine.Slot"/>.
    /// </summary>
    bool ApplyPutInMachineInput(PutInMachine put, ItemOwner srcOwner, InventoryView src, int idx, InventoryItemView item, int want, uint ping,
        long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == put.Site);
        if (machine is null || put.Slot >= machine.Inputs.Count) return false;

        var input = machine.Inputs[put.Slot];
        if (input.Idle || input.Item != item.Record) return false;

        int n = Math.Min(input.Capacity - input.Count, want);
        if (n <= 0) return false;

        var inputs = new List<MachineSlotView>(machine.Inputs);
        inputs[put.Slot] = IncrementSlot(input, n, item);
        SetGrid(srcOwner, RemoveUnits(src, idx, n, out _), ping, now, 0);
        _machineSlots[machine.Site] = new MachineSlotsOverride(inputs, machine.Output, machine.Craft?.Done, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes taking an item out of a machine's storage (<c>Slot == -1</c>), output/crafted list (<c>Slot == -2</c>), or input (<c>Slot &gt;= 0</c>).
    /// </summary>
    bool ApplyTakeFromMachine(TakeFromMachine take, uint ping, long now, WorldSnapshot shown)
    {
        var dstOwner = ItemOwner.Of(take.Character);
        var dst = GridOf(shown, dstOwner);
        if (dst is null) return false;

        if (take.Slot == -2) return ApplyTakeFromMachineOutput(take, dstOwner, dst, ping, now, shown);
        if (take.Slot >= 0) return ApplyTakeFromMachineInput(take, dstOwner, dst, ping, now, shown);

        var srcOwner = ItemOwner.AtSite(take.Site);
        var src = GridOf(shown, srcOwner);
        if (src is null) return false;

        if (FindByIndex(src, take.Index) is not var (idx, item) || item.StealChance is not null) return false;

        var rec = RecordOf(item.Record);
        if (IsBlueprint(rec)) return false;

        if (IsMoney(rec))
        {
            SetGrid(srcOwner, RemoveUnits(src, idx, item.Quantity, out _), ping, now, 0);
            return true;
        }

        int want = take.Count <= 0 ? item.Quantity : Math.Min(take.Count, item.Quantity);
        int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, take.BagFirst, tryEquip: true, Database?.Invoke(),
            out var updatedDst);
        if (moved <= 0) return false;

        SetGrid(srcOwner, RemoveUnits(src, idx, moved, out _), ping, now, 0);
        SetGrid(dstOwner, updatedDst, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes taking finished items out of a machine's <c>Output</c> or crafting bench <c>Craft.Done</c> (<c>Slot == -2</c>).
    /// </summary>
    bool ApplyTakeFromMachineOutput(TakeFromMachine take, ItemOwner dstOwner, InventoryView dst, uint ping, long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == take.Site);
        if (machine is null) return false;

        var db = Database?.Invoke();
        if (machine.Craft is { } craft)
        {
            if (take.Index < 0 || take.Index >= craft.Done.Count) return false;

            var item = craft.Done[take.Index];
            int want = take.Count <= 0 ? item.Quantity : Math.Min(take.Count, item.Quantity);
            int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, take.BagFirst, tryEquip: true, db,
                out var updatedDst);
            if (moved <= 0) return false;

            var done = new List<InventoryItemView>(craft.Done);
            if (moved >= item.Quantity) done.RemoveAt(take.Index);
            else done[take.Index] = item with { Quantity = item.Quantity - moved };

            SetGrid(dstOwner, updatedDst, ping, now, 0);
            _machineSlots[machine.Site] = new MachineSlotsOverride(machine.Inputs, machine.Output, done, ping, now, 0);
            return true;
        }

        if (machine.Output is not { Count: > 0 } output) return false;

        int takeWant = take.Count <= 0 ? output.Count : Math.Min(take.Count, output.Count);
        var outItem = SlotItemView(output, takeWant);
        int taken = AddAutoToCharacter(dst, shown, dstOwner, outItem, take.BagFirst, tryEquip: true, db, out var nextDst);
        if (taken <= 0) return false;

        SetGrid(dstOwner, nextDst, ping, now, 0);
        _machineSlots[machine.Site] = new MachineSlotsOverride(machine.Inputs, DecrementSlot(output, taken), null, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes taking items out of a machine's recipe input slot <see cref="TakeFromMachine.Slot"/> (strays first).
    /// </summary>
    bool ApplyTakeFromMachineInput(TakeFromMachine take, ItemOwner dstOwner, InventoryView dst, uint ping, long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == take.Site);
        if (machine is null || take.Slot >= machine.Inputs.Count) return false;

        var input = machine.Inputs[take.Slot];
        var db = Database?.Invoke();
        if (input.Stray is { Count: > 0 } stray)
        {
            int want = take.Count <= 0 ? stray.Count : Math.Min(take.Count, stray.Count);
            int moved = AddAutoToCharacter(dst, shown, dstOwner, StrayItemView(stray, want), take.BagFirst, tryEquip: true, db, out var updatedDst);
            if (moved <= 0) return false;

            MachineStrayView? nextStray = moved >= stray.Count ? null
                : stray with { Count = stray.Count - moved, Held = stray.Held is { } sh ? sh with { Quantity = stray.Count - moved } : null };
            var inputs = new List<MachineSlotView>(machine.Inputs);
            inputs[take.Slot] = input with { Stray = nextStray };
            SetGrid(dstOwner, updatedDst, ping, now, 0);
            _machineSlots[machine.Site] = new MachineSlotsOverride(inputs, machine.Output, machine.Craft?.Done, ping, now, 0);
            return true;
        }

        if (input.Count <= 0) return false;

        int takeWant = take.Count <= 0 ? input.Count : Math.Min(take.Count, input.Count);
        int taken = AddAutoToCharacter(dst, shown, dstOwner, SlotItemView(input, takeWant), take.BagFirst, tryEquip: true, db, out var nextDst);
        if (taken <= 0) return false;

        var nextInputs = new List<MachineSlotView>(machine.Inputs);
        nextInputs[take.Slot] = DecrementSlot(input, taken);
        SetGrid(dstOwner, nextDst, ping, now, 0);
        _machineSlots[machine.Site] = new MachineSlotsOverride(nextInputs, machine.Output, machine.Craft?.Done, ping, now, 0);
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
        int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, take.BagFirst, tryEquip: true, Database?.Invoke(),
            out var updatedDst);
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
        int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, put.BagFirst, tryEquip: true, Database?.Invoke(),
            out var updatedDst);
        if (moved <= 0) return false;

        SetGrid(srcOwner, RemoveUnits(src, idx, moved, out _), ping, now, 0);
        SetGrid(dstOwner, updatedDst, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes a right-click quick move between two character windows or within one character's own windows (including auto-equip, unequip, bags,
    /// prosthetics, blueprints, and money).
    /// </summary>
    bool ApplyQuickMove(QuickMoveItem quick, uint ping, long now, WorldSnapshot shown)
    {
        var srcOwner = ItemOwner.Of(quick.Character);
        var src = GridOf(shown, srcOwner);
        if (src is null) return false;

        if (FindItem(src, quick.Item) is not var (idx, item) || item.Lock is not null) return false;

        var rec = RecordOf(item.Record);
        if (IsMoney(rec))
        {
            SetGrid(srcOwner, RemoveUnits(src, idx, item.Quantity, out _), ping, now, 0);
            return true;
        }

        if (!quick.Into.IsNone) return ApplyQuickMoveInto(quick, srcOwner, src, idx, item, rec, ping, now, shown);

        if (IsBlueprint(rec))
        {
            if (shown.Rules.LearnInPlace || !BlueprintUnknown(rec!, shown)) return false;

            SetGrid(srcOwner, RemoveUnits(src, idx, 1, out _), ping, now, 0);
            return true;
        }

        return ApplyQuickMoveOwn(quick, srcOwner, src, idx, item, rec, ping, now, shown);
    }

    /// <summary>
    /// Echoes a right-click move into another open character window.
    /// </summary>
    bool ApplyQuickMoveInto(QuickMoveItem quick, ItemOwner srcOwner, InventoryView src, int idx, InventoryItemView item, GameRecord? rec, uint ping,
        long now, WorldSnapshot shown)
    {
        if (quick.Into == quick.Character || !InventoryCommands.IsMovableSection(item.Section)) return false;
        if (item.Section == "backpack_attach" && item.BagItems > 0) return false;
        if (IsBlueprint(rec)) return false;

        var dstOwner = ItemOwner.Of(quick.Into);
        var dst = GridOf(shown, dstOwner);
        if (dst is null) return false;

        int want = quick.All ? item.Quantity : 1;
        int moved = AddAutoToCharacter(dst, shown, dstOwner, item with { Quantity = want }, quick.IntoBag, tryEquip: true, Database?.Invoke(),
            out var updatedDst);
        if (moved <= 0) return false;

        SetGrid(srcOwner, RemoveUnits(src, idx, moved, out _), ping, now, 0);
        SetGrid(dstOwner, updatedDst, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes a right-click move within one character's own inventory (unequip worn/limb to grid, equip grid item, wear bag, fit limb, or move
    /// between main grid and open bag).
    /// </summary>
    bool ApplyQuickMoveOwn(QuickMoveItem quick, ItemOwner owner, InventoryView grid, int idx, InventoryItemView item, GameRecord? rec, uint ping,
        long now, WorldSnapshot shown)
    {
        var db = Database?.Invoke();
        var character = CharacterOf(shown, owner.Character);
        bool shut = character is not null && MainClosed(character);

        if (InventoryCommands.IsLimbSection(item.Section))
        {
            var without = RemoveUnits(grid, idx, 1, out var taken);
            InventoryView placed = without;
            int moved = !shut ? AddAuto(without, "main", taken, StackLimitOf(taken, shown, owner, "main", db), out placed) : 0;
            if (moved <= 0 && quick.BagOpen && grid.BagWidth > 0)
                moved = AddAuto(without, "backpack_content", taken, StackLimitOf(taken, shown, owner, "backpack_content", db), out placed);

            if (moved <= 0) return false;

            SetGrid(owner, placed, ping, now, 0);
            return true;
        }

        if (InventoryCommands.IsEquipmentSection(item.Section))
        {
            if (item.Section == "backpack_attach" && item.BagItems > 0) return false;

            int want = quick.All ? item.Quantity : 1;
            var without = RemoveUnits(grid, idx, want, out var taken);
            InventoryView placed = without;
            int moved = !shut ? AddAuto(without, "main", taken, StackLimitOf(taken, shown, owner, "main", db), out placed) : 0;
            if (moved <= 0 && item.Section != "backpack_attach" && quick.BagOpen && grid.BagWidth > 0 && item.BagItems <= 0)
                moved = AddAuto(without, "backpack_content", taken, StackLimitOf(taken, shown, owner, "backpack_content", db), out placed);

            if (moved <= 0) return false;

            SetGrid(owner, placed, ping, now, 0);
            return true;
        }

        // Grid item: try auto-equip, wear bag, or fit prosthetic limb first (one unit per step).
        if (rec is not null)
        {
            var withoutOne = RemoveUnits(grid, idx, 1, out var unit);
            if (TryEquip(withoutOne, character, unit, rec, out var equipped))
            {
                SetGrid(owner, equipped, ping, now, 0);
                return true;
            }

            if (item.Section == "main" && item.BagItems <= 0 && TryWearBag(withoutOne, character, unit, rec, out var wornBag))
            {
                SetGrid(owner, wornBag, ping, now, 0);
                return true;
            }

            if (TryFitLimb(withoutOne, character, unit, rec, out var fitted))
            {
                SetGrid(owner, fitted, ping, now, 0);
                return true;
            }
        }

        string? destSection = item.Section == "backpack_content" && !shut ? "main"
            : item.Section == "main" && quick.BagOpen && grid.BagWidth > 0 && item.BagItems <= 0 ? "backpack_content"
            : null;
        if (destSection is null) return false;

        int count = quick.All ? item.Quantity : 1;
        var removed = RemoveUnits(grid, idx, count, out var moving);
        int destLimit = StackLimitOf(moving, shown, owner, destSection, db);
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

    #region Arrange, Trade, Dye & Closures

    /// <summary>
    /// Echoes <see cref="ArrangeInventory"/> on a character's main grid or worn bag.
    /// </summary>
    bool ApplyArrangeInventory(ArrangeInventory arrange, uint ping, long now, WorldSnapshot shown)
    {
        var owner = ItemOwner.Of(arrange.Character);
        var grid = GridOf(shown, owner);
        if (grid is null) return false;

        string section = arrange.Bag ? "backpack_content" : "main";
        var db = Database?.Invoke();
        if (ArrangeSection(grid, section, i => StackLimitOf(i, shown, owner, section, db)) is not { } arranged)
            return false;

        SetGrid(owner, arranged, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="ArrangeMachine"/> on a machine storage grid or open container.
    /// </summary>
    bool ApplyArrangeMachine(ArrangeMachine arrange, uint ping, long now, WorldSnapshot shown)
    {
        var owner = ItemOwner.AtSite(arrange.Site);
        var grid = GridOf(shown, owner);
        if (grid is null) return false;

        var db = Database?.Invoke();
        if (ArrangeSection(grid, "main", i => StackLimitOf(i, shown, owner, "main", db)) is not { } arranged)
            return false;

        SetGrid(owner, arranged, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="ArrangeStock"/> on the open trade's stock grid.
    /// </summary>
    bool ApplyArrangeStock(uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Trade is not { } trade) return false;

        var db = Database?.Invoke();
        if (ArrangeTradeStock(trade.Stock, trade.StockWidth, trade.StockHeight, i => StockStackLimitOf(i.Record, i.Quantity, db)) is not var (stock, height))
            return false;

        _trade = new TradeOverride(trade with { Stock = stock, StockHeight = height }, null, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes right-click or cell-dropped <see cref="BuyItem"/> from the open trade's stock.
    /// </summary>
    bool ApplyBuyItem(BuyItem buy, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Trade is not { } trade) return false;
        if (FindTradeItem(trade.Stock, buy.Item, checkSection: false) is not var (idx, stockItem)) return false;
        if (stockItem.BagItems > 0) return false;

        var rec = RecordOf(stockItem.Record);
        if (IsBlueprint(rec) && shown.Rules.LearnInPlace) return false;

        var buyerId = buy.Into.IsNone ? trade.Customer : buy.Into;
        var buyerOwner = ItemOwner.Of(buyerId);
        var buyerGrid = GridOf(shown, buyerOwner);
        if (buyerGrid is null) return false;

        int want = Math.Clamp(buy.Quantity, 1, stockItem.Quantity);
        int affordable = stockItem.UnitPrice <= 0 ? want : (int)Math.Min(want, trade.PlayerMoney / stockItem.UnitPrice);
        if (affordable <= 0) return false;

        var db = Database?.Invoke();
        var incoming = ToInventoryView(stockItem, affordable);
        InventoryView updatedGrid;
        int placed;
        if (buy.Section is { } section)
        {
            if (!CanPlaceInSection(shown, buyerOwner, section, incoming, db)) return false;

            int limit = StackLimitOf(incoming, shown, buyerOwner, section, db);
            if (PlaceAt(buyerGrid, section, incoming, limit, buy.X, buy.Y, allowSwap: false, rec) is not { Placed: > 0 } result)
                return false;
            (updatedGrid, placed) = (result.Grid, result.Placed);
        }
        else
        {
            placed = AddAutoToCharacter(buyerGrid, shown, buyerOwner, incoming, buy.Equip && buy.IntoBag, buy.Equip, db, out updatedGrid);
            if (placed <= 0) return false;
        }

        long cost = placed == stockItem.Quantity ? stockItem.Price : stockItem.UnitPrice * placed;
        long nextPlayerMoney = trade.PlayerMoney - cost;
        long nextShopMoney = trade.ShopMoney + cost;
        var nextStock = RemoveTradeUnits(trade.Stock, idx, placed);

        SetGrid(buyerOwner, updatedGrid, ping, now, 0);
        _trade = new TradeOverride(trade with { Stock = nextStock, PlayerMoney = nextPlayerMoney, ShopMoney = nextShopMoney },
            nextPlayerMoney, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes right-click or cell-dropped <see cref="SellItem"/> into the open trade's stock, skipping items with fence rolls or smuggling blocks.
    /// A sale out of a machine's window waits for the server, as the trade's view prices no machine's goods.
    /// </summary>
    bool ApplySellItem(SellItem sell, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Trade is not { } trade || sell.Site is not null) return false;

        var sellerId = sell.From.IsNone ? trade.Customer : sell.From;
        if (!trade.GoodsOf.TryGetValue(sellerId, out var goods)) goods = sellerId == trade.Customer ? trade.Goods : [];
        if (FindTradeItem(goods, sell.Item) is not var (_, goodsItem)) return false;
        if (goodsItem.FenceOdds is not null || goodsItem.FenceChance is not null) return false;
        if (goodsItem.Illegal && !trade.BuysIllegal) return false;
        if (goodsItem.Stolen && !trade.BuysStolen) return false;
        if (goodsItem.Lock is not null || goodsItem.BagItems > 0) return false;

        var sellerOwner = ItemOwner.Of(sellerId);
        var sellerGrid = GridOf(shown, sellerOwner);
        if (sellerGrid is null || FindItem(sellerGrid, sell.Item) is not var (idx, item)) return false;
        if (!InventoryCommands.IsMovableSection(item.Section) || item.Lock is not null) return false;

        var rec = RecordOf(item.Record);
        if (IsBlueprint(rec) && shown.Rules.LearnInPlace) return false;

        int want = Math.Clamp(sell.Quantity, 1, item.Quantity);
        int affordable = goodsItem.UnitPrice <= 0 ? want : (int)Math.Min(want, trade.ShopMoney / goodsItem.UnitPrice);
        if (affordable <= 0) return false;

        var db = Database?.Invoke();
        int limit = StockStackLimitOf(item.Record, affordable, db);
        if (!TryAddToStock(trade, goodsItem, affordable, limit, sell.X, sell.Y, out var nextStock, out int nextHeight, out int placed))
            return false;

        long revenue = placed == goodsItem.Quantity ? goodsItem.Price : goodsItem.UnitPrice * placed;
        long nextPlayerMoney = trade.PlayerMoney + revenue;
        long nextShopMoney = trade.ShopMoney - revenue;
        var nextTrade = UpdateGoodsAfterSell(trade, sellerId, goodsItem, placed) with
        {
            Stock = nextStock,
            StockHeight = nextHeight,
            PlayerMoney = nextPlayerMoney,
            ShopMoney = nextShopMoney,
        };

        SetGrid(sellerOwner, RemoveUnits(sellerGrid, idx, placed, out _), ping, now, 0);
        _trade = new TradeOverride(nextTrade, nextPlayerMoney, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="CloseTrade"/> by clearing <see cref="WorldSnapshot.Trade"/> immediately.
    /// </summary>
    bool ApplyCloseTrade(uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Trade is null) return false;

        _trade = new TradeOverride(null, null, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="CloseContainer"/> by clearing <see cref="WorldSnapshot.OpenContainer"/> immediately.
    /// </summary>
    bool ApplyCloseContainer(uint ping, long now, WorldSnapshot shown)
    {
        if (shown.OpenContainer is not { Length: > 0 } site) return false;

        _containerClosed = new ContainerCloseOverride(site, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetItemDye"/> by toggling <see cref="InventoryItemView.DyeEnabled"/> on the matching worn item.
    /// </summary>
    bool ApplySetItemDye(SetItemDye dye, uint ping, long now, WorldSnapshot shown)
    {
        var owner = ItemOwner.Of(dye.Character);
        var grid = GridOf(shown, owner);
        if (grid is null || !InventoryCommands.IsHideableSlot(dye.Section)) return false;

        if (FindByIndex(grid, dye.Index) is not var (idx, item)) return false;
        if (item.Section != dye.Section || item.Record != dye.Record || item.DyeEnabled == dye.Enabled) return false;

        var items = new List<InventoryItemView>(grid.Items);
        items[idx] = item with { DyeEnabled = dye.Enabled };
        SetGrid(owner, grid with { Items = items }, ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="ReadBlueprint"/> when consuming a blueprint (<c>!LearnInPlace</c>) or deducting cats from stock under <c>LearnInPlace</c>.
    /// </summary>
    bool ApplyReadBlueprint(ReadBlueprint read, uint ping, long now, WorldSnapshot shown)
    {
        var rec = RecordOf(read.Item.Record);
        if (rec is null || !BlueprintUnknown(rec, shown)) return false;

        if (read.From.Holder == ItemHolder.Stock)
        {
            if (!shown.Rules.LearnInPlace || shown.Trade is not { } trade) return false;
            if (FindTradeItem(trade.Stock, read.Item, checkSection: false) is not var (_, stockItem)) return false;
            if (trade.PlayerMoney < stockItem.UnitPrice) return false;

            long nextMoney = trade.PlayerMoney - stockItem.UnitPrice;
            _trade = new TradeOverride(trade with { PlayerMoney = nextMoney, ShopMoney = trade.ShopMoney + stockItem.UnitPrice },
                nextMoney, ping, now, 0);
            return true;
        }

        if (shown.Rules.LearnInPlace) return false;

        var grid = GridOf(shown, read.From);
        if (grid is null || FindItem(grid, read.Item, read.From.Holder == ItemHolder.Character) is not var (idx, _)) return false;

        SetGrid(read.From, RemoveUnits(grid, idx, 1, out _), ping, now, 0);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="ReadMapItem"/> by removing one map unit when not under <c>LearnInPlace</c>.
    /// </summary>
    bool ApplyReadMapItem(ReadMapItem map, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Rules.LearnInPlace) return false;

        var owner = ItemOwner.Of(map.Character);
        var grid = GridOf(shown, owner);
        if (grid is null || FindItem(grid, map.Item) is not var (idx, _)) return false;

        SetGrid(owner, RemoveUnits(grid, idx, 1, out _), ping, now, 0);
        return true;
    }

    #endregion

    #region State Helpers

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
        else if (from.Holder == ItemHolder.Site && _machineSlots.TryGetValue(from.Site, out var m))
            _machineSlots[from.Site] = m with { Ping = ping, SentAt = now, HeldSerial = heldSerial };
        else if (from.Holder == ItemHolder.Stock && _trade is { } t)
            _trade = t with { Ping = ping, SentAt = now, HeldSerial = heldSerial };
    }

    /// <summary>
    /// Looks up <paramref name="recordId"/> in the loaded database, or null when unavailable.
    /// </summary>
    GameRecord? RecordOf(string recordId) => string.IsNullOrEmpty(recordId) ? null : Database?.Invoke()?.Find(recordId);

    /// <summary>
    /// Whether blueprint record <paramref name="rec"/> teaches a research not yet in <see cref="ResearchSnapshot.Known"/>.
    /// </summary>
    static bool BlueprintUnknown(GameRecord rec, WorldSnapshot shown)
    {
        if (rec.Type != FcsRecordType.Blueprint) return false;

        var refs = rec.GetReferences("research");
        if (refs.Count == 0) return false;

        for (int i = 0; i < refs.Count; i++)
            if (!shown.Research.Known.Contains(refs[i].TargetStringId)) return true;

        return false;
    }

    /// <summary>
    /// Input slot index for section <c>in1</c> (0) or <c>in2</c> (1); -1 otherwise.
    /// </summary>
    static int InputSlotIndex(string section) => section switch
    {
        "in1" => 0,
        "in2" => 1,
        _ => -1,
    };

    /// <summary>
    /// Builds an <see cref="InventoryItemView"/> representing <paramref name="quantity"/> units from <paramref name="slot"/>.
    /// </summary>
    static InventoryItemView SlotItemView(MachineSlotView slot, int quantity)
    {
        if (slot.Held is { } held) return held with { Quantity = quantity };

        int w = slot.ItemWidth > 0 ? slot.ItemWidth : Math.Max(1, slot.Width);
        int h = slot.ItemHeight > 0 ? slot.ItemHeight : Math.Max(1, slot.Height);
        return new InventoryItemView(0, slot.Item, slot.Name, "main", 0, 0, w, h, quantity, 0, 0);
    }

    /// <summary>
    /// Builds an <see cref="InventoryItemView"/> representing <paramref name="quantity"/> units from a stray stack.
    /// </summary>
    static InventoryItemView StrayItemView(MachineStrayView stray, int quantity) =>
        stray.Held is { } held
            ? held with { Quantity = quantity }
            : new InventoryItemView(0, stray.Item, stray.Name, "main", 0, 0, Math.Max(1, stray.ItemWidth), Math.Max(1, stray.ItemHeight),
                quantity, 0, 0);

    /// <summary>
    /// Decrements a machine slot's count and held item quantity by <paramref name="n"/>.
    /// </summary>
    static MachineSlotView DecrementSlot(MachineSlotView slot, int n)
    {
        int next = Math.Max(0, slot.Count - n);
        var held = next == 0 ? null : slot.Held is { } h ? h with { Quantity = next } : null;
        return slot with { Count = next, Held = held };
    }

    /// <summary>
    /// Increments a machine slot's count and held item quantity by <paramref name="n"/>.
    /// </summary>
    static MachineSlotView IncrementSlot(MachineSlotView slot, int n, InventoryItemView source)
    {
        int next = slot.Count + n;
        var held = (slot.Held ?? source) with { Quantity = next };
        return slot with { Count = next, Held = held };
    }

    /// <summary>
    /// Removes <paramref name="count"/> units from item <paramref name="listIndex"/> in a trade list.
    /// </summary>
    static List<TradeItemView> RemoveTradeUnits(IReadOnlyList<TradeItemView> list, int listIndex, int count)
    {
        var item = list[listIndex];
        var next = new List<TradeItemView>(list.Count);
        if (count >= item.Quantity)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (i == listIndex) continue;

                var other = list[i];
                next.Add(other.Index > item.Index ? other with { Index = other.Index - 1 } : other);
            }
        }
        else
        {
            int left = item.Quantity - count;
            for (int i = 0; i < list.Count; i++)
                next.Add(i == listIndex ? item with { Quantity = left, Price = item.UnitPrice * left } : list[i]);
        }

        return next;
    }

    /// <summary>
    /// Places <paramref name="units"/> of <paramref name="sold"/> into <paramref name="trade"/>'s stock (at an explicit cell or first free cell,
    /// growing stock height when needed).
    /// </summary>
    static bool TryAddToStock(TradeView trade, TradeItemView sold, int units, int limit, int? x, int y,
        out List<TradeItemView> stock, out int height, out int placed)
    {
        stock = [.. trade.Stock];
        height = trade.StockHeight;
        int width = trade.StockWidth;
        placed = 0;
        if (width <= 0 || sold.Width > width || sold.Height <= 0) return false;

        var incoming = sold with { Section = "main", Quantity = units, Price = sold.UnitPrice * units, Buyback = true, BuybackUnits = units };
        if (x is { } tx)
        {
            int cx = Math.Clamp(tx, 0, width - incoming.Width);
            int cy = Math.Max(0, y);
            while (cy + incoming.Height > height) height += 2 * incoming.Height;

            int overlap = -1;
            for (int i = 0; i < stock.Count; i++)
            {
                var o = stock[i];
                if (cx < o.X + o.Width && o.X < cx + incoming.Width && cy < o.Y + o.Height && o.Y < cy + incoming.Height)
                {
                    if (overlap >= 0) return false;
                    overlap = i;
                }
            }

            if (overlap >= 0)
            {
                var ex = stock[overlap];
                if (!CanStackTrade(ex, incoming, limit)) return false;

                int add = Math.Min(limit - ex.Quantity, units);
                if (add <= 0) return false;

                stock[overlap] = ex with { X = cx, Y = cy, Quantity = ex.Quantity + add, Price = ex.Price + ex.UnitPrice * add };
                placed = add;
                return true;
            }

            int put = Math.Min(limit, units);
            stock.Add(incoming with { Index = NextTradeIndex(stock), X = cx, Y = cy, Quantity = put, Price = incoming.UnitPrice * put });
            placed = put;
            return true;
        }

        int left = units;
        if (limit > 1)
        {
            for (int i = 0; i < stock.Count && left > 0; i++)
            {
                var ex = stock[i];
                if (!CanStackTrade(ex, incoming, limit)) continue;

                int add = Math.Min(limit - ex.Quantity, left);
                stock[i] = ex with { Quantity = ex.Quantity + add, Price = ex.Price + ex.UnitPrice * add };
                left -= add;
            }
        }

        while (left > 0)
        {
            while (!FindFirstFreeTrade(stock, incoming.Width, incoming.Height, width, height, out int fx, out int fy))
                height += 2 * incoming.Height;

            FindFirstFreeTrade(stock, incoming.Width, incoming.Height, width, height, out int px, out int py);
            int add = Math.Min(limit, left);
            stock.Add(incoming with { Index = NextTradeIndex(stock), X = px, Y = py, Quantity = add, Price = incoming.UnitPrice * add });
            left -= add;
        }

        placed = units - left;
        return placed > 0;
    }

    /// <summary>
    /// Removes <paramref name="soldUnits"/> from <paramref name="trade"/>'s <see cref="TradeView.Goods"/> / <see cref="TradeView.GoodsOf"/> for
    /// <paramref name="seller"/>.
    /// </summary>
    static TradeView UpdateGoodsAfterSell(TradeView trade, CharacterId seller, TradeItemView sold, int soldUnits)
    {
        IReadOnlyList<TradeItemView> nextGoods = trade.Goods;
        var nextGoodsOf = new Dictionary<CharacterId, IReadOnlyList<TradeItemView>>(trade.GoodsOf);
        if (nextGoodsOf.TryGetValue(seller, out var list))
        {
            int idx = -1;
            for (int i = 0; i < list.Count; i++)
                if (list[i].Index == sold.Index && list[i].Record == sold.Record) { idx = i; break; }

            if (idx >= 0)
            {
                var updated = RemoveTradeUnits(list, idx, soldUnits);
                nextGoodsOf[seller] = updated;
                if (seller == trade.Customer) nextGoods = updated;
            }
        }

        return trade with { Goods = nextGoods, GoodsOf = nextGoodsOf };
    }

    #endregion
}
