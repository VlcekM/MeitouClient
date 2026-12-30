using System.Numerics;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Player;

/// <summary>
/// The item on the mouse (docs/game/ui-screens.md section 6 "Holding an item"; the original's <c>MouseInventory</c>, <b>Observed</b> by decompile):
/// one item at a time is lifted out of a window (<see cref="LiftItem"/>), then placed in a window's section (<see cref="PlaceHeld"/>: moved, merged
/// onto the one stack under it, or swapped with the one item under it, which takes its place on the mouse), given to a squad member
/// (<see cref="GiveHeld"/>), dropped on the ground (<see cref="DropHeld"/>) or put back (<see cref="ReturnHeld"/>). Lifting from the trader's stock
/// buys nothing: the purchase happens when it is placed in the customer's window, priced then; a sale when the customer's item is placed on the
/// stock. The item is world state (<see cref="PlayerState.Held"/>); it goes back when its window closes or its holder goes down
/// (<see cref="KeepHeld"/>) and before a save (<see cref="World.ReturnHeldItem"/>). The <see cref="PlayerSystem"/> owns it; the crime side of a
/// move is <see cref="HeldItemTheft"/>.
/// </summary>
sealed class HeldItems(PopulationData? data)
{
    /// <summary>
    /// How far a held item reaches another owner (<c>FUN_14070d290</c>, <b>Observed</b>): within 1000 units normally, 60 when it is being stolen (a
    /// non-player window's).
    /// </summary>
    public const float GiveRange = 1000, StealRange = 60;

    /// <summary>
    /// The message for an item locked on its wearer, lifted or right-clicked.
    /// </summary>
    internal const string LockedText =
        "This item is locked in place and cannot be removed. You can try to pick the lock, find a saw, or use brute strength.";

    /// <summary>
    /// Re-dresses a character whose worn items changed (null without game data).
    /// </summary>
    readonly CharacterAssembly? _assembly = data is null ? null : new(data);

    /// <summary>
    /// Applies a held-item command (<see cref="HeldCommand"/>), noting its serial.
    /// </summary>
    internal void Input(World world, HeldCommand command)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;

        seat.HeldSerial = command.Serial;
        switch (command)
        {
            case LiftItem lift: Lift(world, seat, lift);
            break;
            case PlaceHeld place: Place(world, seat, place);
            break;
            case GiveHeld give: Give(world, seat, give);
            break;
            case DropHeld: DropHeldItem(world, seat);
            break;
            case ReturnHeld: ReturnHeldItem(world, seat);
            break;
            case RotateHeld: Rotate(seat);
            break;
            case DebugHoldItem hold: HoldMade(world, seat, hold);
            break;
            case DebugDestroyHeld: seat.Held = null;
            break;
        }
    }

    #region Windows and items

    /// <summary>
    /// The inventory of a character window a held item of <paramref name="seat"/> may come out of or go into: one of its faction's characters, or the
    /// open loot's body when <paramref name="actor"/> is its looter; with <paramref name="putting"/> also when the actor is another character that
    /// may work the loot (<see cref="Carrying.CarrySystem.MayWorkLoot"/>: the original's window pair keeps the loot open when the selection changes,
    /// and the newly shown character's items go into it, <b>Observed</b>).
    /// </summary>
    internal static Inventory? CharacterWindow(World world, PlayerSeat seat, CharacterId who, CharacterId actor, out CharacterCold? cold,
        bool putting = false)
    {
        cold = null;
        var table = world.Characters;
        if (!table.TryResolveNext(who, out int slot) || table.Cold(slot) is not { Inventory: { } inventory } c) return null;
        if (!(c.IsPlayer && seat.Faction.Includes(c)) && !OnOpenLoot(world, seat, who, actor, putting)) return null;

        cold = c;
        return inventory;
    }

    /// <summary>
    /// Whether <paramref name="body"/> is the body of <paramref name="seat"/>'s open loot and <paramref name="actor"/> its looter, or with
    /// <paramref name="putting"/> another character that may work the loot.
    /// </summary>
    static bool OnOpenLoot(World world, PlayerSeat seat, CharacterId body, CharacterId actor, bool putting) =>
        world.SystemOf<Carrying.CarrySystem>()?.OpenLoot(world, seat) is { } open && open.Body == body
        && (open.Looter == actor || putting && Carrying.CarrySystem.MayWorkLoot(world, actor, open.Looter, open.Body));

    /// <summary>
    /// The inventory directly holding <paramref name="item"/>: the root, or the worn bag's contents.
    /// </summary>
    internal static Inventory? HolderOf(Inventory root, ItemInstance item) =>
        root.Items.Contains(item) ? root : root.Backpack?.Contents is { } bag && bag.Items.Contains(item) ? bag : null;

    /// <summary>
    /// Whether <paramref name="item"/> is the one the window's token names (its record, cell, quantity and optionally section and quality).
    /// </summary>
    internal static bool Matches(ItemInstance? item, InventoryItemToken t, bool section = true, bool checkQuality = true) =>
        item is not null && item.Record == t.Record
        && (!section || item.Section == t.Section)
        && item.X == t.X && item.Y == t.Y && item.Quantity == t.Quantity && (!checkQuality || item.Quality == t.Quality);

    /// <summary>
    /// The item in <paramref name="items"/> matching <paramref name="t"/>: checks <see cref="InventoryItemToken.Index"/> first, then scans for a
    /// matching item so back-to-back moves in multiplayer do not drop when an earlier removal shifts list indices.
    /// </summary>
    internal static ItemInstance? Find(IEnumerable<ItemInstance> items, InventoryItemToken t, bool section = true, bool checkMarks = false,
        bool checkQuality = true)
    {
        if (items is IList<ItemInstance> list)
        {
            if ((uint)t.Index < (uint)list.Count && MatchesToken(list[t.Index], t, section, checkMarks, checkQuality)) return list[t.Index];
            for (int i = 0; i < list.Count; i++)
                if (MatchesToken(list[i], t, section, checkMarks, checkQuality)) return list[i];

            return null;
        }

        ItemInstance? fallback = null;
        int index = 0;
        foreach (var item in items)
        {
            if (MatchesToken(item, t, section, checkMarks, checkQuality))
            {
                if (index == t.Index) return item;
                fallback ??= item;
            }

            index++;
        }

        return fallback;
    }

    /// <summary>
    /// Whether <paramref name="item"/> matches <paramref name="t"/>, optionally checking section, mod tags and quality.
    /// </summary>
    static bool MatchesToken(ItemInstance? item, InventoryItemToken t, bool section, bool checkMarks, bool checkQuality) =>
        Matches(item, t, section, checkQuality) && (!checkMarks || t.MarksOf(item!));

    /// <summary>
    /// <paramref name="units"/> of <paramref name="item"/>: the item itself when that is all of it, else a split-off copy of full units (the stack
    /// keeps its partly used one).
    /// </summary>
    static ItemInstance Part(ItemInstance item, int units)
    {
        if (units >= item.Quantity) return item;
        var part = item.WithQuantity(units);   // the first units, with their receipt's first coins
        item.Quantity -= units;
        return part;
    }

    /// <summary>
    /// A machine window's input slot section (<c>in1</c>, <c>in2</c>, the layout's names) as an input index; -1 for any other.
    /// </summary>
    internal static int InputIndex(string section) => section is ['i', 'n', var d] && d is >= '1' and <= '9' ? d - '1' : -1;

    #endregion

    #region Lift

    /// <summary>
    /// What a lift takes out of <paramref name="holder"/> (<c>FUN_1407139a0</c>): the whole stack when <paramref name="count"/> reaches its
    /// quantity, else <paramref name="count"/> units (at least one).
    /// </summary>
    static ItemInstance Split(Inventory holder, ItemInstance item, int count)
    {
        count = Math.Max(1, count);
        if (count >= item.Quantity)
        {
            holder.Items.Remove(item);
            return item;
        }
        return Part(item, count);
    }

    /// <summary>
    /// Puts <paramref name="unit"/> on the mouse, remembering where it came from.
    /// </summary>
    static void Hold(PlayerSeat seat, LiftItem lift, ItemInstance unit, Inventory? grid, string section, int x, int y, bool forTrade = false) =>
        seat.Held = new HeldItem
        {
            Item = unit,
            From = lift.From,
            Grid = grid,
            Section = section,
            X = x,
            Y = y,
            Rotated = unit.Rotated,
            Actor = lift.Actor,
            ForTrade = forTrade,
        };

    /// <summary>
    /// Puts a new item on the mouse (<see cref="DebugHoldItem"/>), from <see cref="ItemOwner.Nowhere"/>; nothing while one is held or when the item
    /// cannot be made.
    /// </summary>
    void HoldMade(World world, PlayerSeat seat, DebugHoldItem hold)
    {
        if (seat.Held is not null || data is null) return;
        if (DebugGiveItem.Make(data, hold.Record, Math.Max(1, hold.Quantity), hold.Quality, hold.Exact) is not { } made) return;

        seat.Held = new HeldItem { Item = made, From = ItemOwner.Nowhere, Section = "", Actor = hold.Actor };
    }

    /// <summary>
    /// Turns the held item a quarter (<see cref="RotateHeld"/>); nothing for a square one.
    /// </summary>
    static void Rotate(PlayerSeat seat)
    {
        if (seat.Held is not { Item: var item } || item.Width == item.Height) return;

        item.Rotated = !item.Rotated;
    }

    /// <summary>
    /// Lifts an item out of a character window, the trader's stock or a site; nothing while one is held.
    /// </summary>
    void Lift(World world, PlayerSeat seat, LiftItem lift)
    {
        if (seat.Held is not null) return;
        switch (lift.From.Holder)
        {
            case ItemHolder.Character:
                LiftFromCharacter(world, seat, lift);
                return;
            case ItemHolder.Stock:
                LiftFromStock(world, seat, lift);
                return;
            case ItemHolder.Site:
                LiftFromSite(world, seat, lift);
                return;
        }
    }

    /// <summary>
    /// A lift out of a character window: a movable or limb section's item that is not locked on; a fitted prosthetic leaves a stump.
    /// </summary>
    void LiftFromCharacter(World world, PlayerSeat seat, LiftItem lift)
    {
        var t = lift.Item;
        if (CharacterWindow(world, seat, lift.From.Character, lift.Actor, out var cold) is not { } root) return;
        if (Factions.ClanShield.KeepsGoods(world, lift.Actor, lift.From)) return;
        var item = Find(root.All(), t);
        if (item is null || !(InventoryCommands.IsMovableSection(item.Section) || InventoryCommands.IsLimbSection(item.Section))
                || HolderOf(root, item) is not { } holder)
            return;
        if (item.LockedOn)
        {
            world.Post(seat.Faction, LockedText);
            return;
        }
        if (Trading.BlueprintReading.Refuses(world, item, seat.Faction)) return;
        if (InventoryCommands.LimbSlotOf(item.Section) is >= 0 and var limb)
        {
            // A fitted prosthetic comes off: the limb is a stump while it is held.
            if (cold!.Medical?.LimbPart(limb) is not { Limb: Bodies.LimbState.Replaced } part || part.ReplacementItem != item)
                return;
            cold.Medical.RemoveReplacement(limb);
        }
        var (section, x, y) = (item.Section, item.X, item.Y);
        Hold(seat, lift, Split(holder, item, lift.Count), root, section, x, y);
        if (InventoryCommands.IsEquipmentSection(section) || InventoryCommands.IsLimbSection(section))
            _assembly?.RefreshEquipment(cold!);
    }

    /// <summary>
    /// A lift out of the open trade's stock, by its customer only.
    /// </summary>
    static void LiftFromStock(World world, PlayerSeat seat, LiftItem lift)
    {
        var t = lift.Item;
        if (world.SystemOf<Trading.TradeSystem>()?.OpenStock(world, seat, out var buyer) is not { } stock || buyer != lift.Actor)
            return;
        var item = Find(stock.All(), t);
        if (item is null || HolderOf(stock, item) is not { } holder) return;
        if (Trading.BlueprintReading.Refuses(world, item, seat.Faction)) return;
        Hold(seat, lift, Split(holder, item, lift.Count), stock, item.Section, item.X, item.Y);
    }

    /// <summary>
    /// A lift out of an open container, a storage or bench grid (<c>main</c>), a machine's input (<c>in1</c>, <c>in2</c>) or its output or crafted
    /// items (<c>out</c>). The original's lift asks no reach (<c>FUN_1407139a0</c> gives <c>FUN_14070d290</c> the building as both owners), only its
    /// drop does; Meitou asks the character's at the lift, except of a machine that trades with the open trade
    /// (<see cref="HeldItem.ForTrade"/>), so a drag sells wherever the right click does.
    /// </summary>
    void LiftFromSite(World world, PlayerSeat seat, LiftItem lift)
    {
        var t = lift.Item;
        string site = lift.From.Site;
        bool shielded = Factions.ClanShield.KeepsGoods(world, lift.Actor, lift.From);
        if (ContainerSections.Find(world, site, t.Section) is { } spot)
        {
            if (!shielded) LiftFromSection(world, seat, lift, spot);
            return;
        }
        if (ContainerAccess.ContainerFor(world, site, lift.Actor, out var opener) is { } container)
        {
            if (opener is null || shielded || seat.OpenContainer != site) return;
            var grid = container.Contents!;
            var item = Find(grid.Items, t, section: false);
            if (item is null || ContainerSections.Find(world, site, item.Section) is not null) return;
            if (Trading.BlueprintReading.Refuses(world, item, seat.Faction)) return;
            if (ContainerSections.GridRefusal(world, site, container, item, lift.Actor, StorageUse.Take) is { } kept)
            {
                if (kept.Length > 0) world.Post(seat.Faction, kept);
                return;
            }

            string section = GroundBags.IsKey(site) ? "backpack_content" : "main";
            Hold(seat, lift, Split(grid, item!, lift.Count), grid, section, item!.X, item.Y);
            world.Machines.Touch();
            return;
        }

        if (world.SystemOf<Production.ProductionSystem>() is not { } production) return;
        if (!shielded && production.Reach(world, lift.Actor, site, fromSite: true, out _, quiet: true) is { } near)
            LiftFromMachine(world, seat, lift, near, forTrade: false);
        else if (world.SystemOf<Trading.TradeSystem>()?.TradesAt(world, seat, site, quiet: true) is { } trading)
            LiftFromMachine(world, seat, lift, trading, forTrade: true);
        else if (!shielded) production.Reach(world, lift.Actor, site, fromSite: true, out _);   // says why
    }

    /// <summary>
    /// A lift out of a section of a mod's container (<see cref="ContainerSections"/>), by a character in its reach, when its mods let the item
    /// out (<see cref="IContainerSource.Refuses"/>).
    /// </summary>
    static void LiftFromSection(World world, PlayerSeat seat, LiftItem lift, ContainerSpot spot)
    {
        var t = lift.Item;
        var item = Find(spot.Grid.Items, t);
        if (item is null || !ContainerSections.Reached(world, spot, lift.Actor)) return;
        if (Trading.BlueprintReading.Refuses(world, item, seat.Faction)) return;
        if (ContainerSections.TakeRefusal(world, spot, item, lift.Actor) is { } refusal)
        {
            if (refusal.Length > 0) world.Post(seat.Faction, refusal);
            return;
        }

        Hold(seat, lift, Split(spot.Grid, item, lift.Count), spot.Grid, t.Section, item.X, item.Y);
        world.Machines.Touch();
    }

    /// <summary>
    /// The machine section a lift names that holds leftovers of the lifted record; null for any other.
    /// </summary>
    internal static Production.InputSlot? StrayInput(Production.Machine m, InventoryItemToken t)
    {
        int k = InputIndex(t.Section);
        if (k < 0 || k >= m.Inputs.Length) return null;

        return m.Inputs[k].Strays.Exists(s => s.Item == t.Record) ? m.Inputs[k] : null;
    }

    /// <summary>
    /// A lift out of a machine in reach, or of one that only trades (<paramref name="forTrade"/>): its storage grid, its crafted items or its input
    /// or output counts (a new item of the slot's record); its window is redrawn after a lift.
    /// </summary>
    void LiftFromMachine(World world, PlayerSeat seat, LiftItem lift, Production.Machine m, bool forTrade)
    {
        var t = lift.Item;
        if (t.Section == "main")
        {
            if (m.Storage is not { } storage || m.Closed || Find(storage.Items, t, section: false) is not { } item
                    || Trading.BlueprintReading.Refuses(world, item, seat.Faction))
                return;
            Hold(seat, lift, Split(storage, item, lift.Count), storage, "main", item.X, item.Y, forTrade);
        }
        else if (t.Section == "out" && m.Craft is { } craft)
        {
            if (craft.Done.ElementAtOrDefault(t.Index) is not { } item || item.Record != t.Record) return;
            int count = Math.Max(1, lift.Count);
            bool whole = count >= item.Quantity;
            if (whole) craft.Done.Remove(item);
            Hold(seat, lift, whole ? item : Part(item, count), null, "out", t.Index, 0, forTrade);
        }
        else if (StrayInput(m, t) is { } input)
        {
            // A bench section's leftover (Production.InputSlot.Strays), shown as its first item.
            int n = Math.Min(Math.Max(1, lift.Count), input.Strays.Find(s => s.Item == t.Record)!.Count);
            if (data?.Items.Create(t.Record, n) is not { } made) return;

            input.TakeStray(t.Record, n);
            Hold(seat, lift, made, null, t.Section, 0, 0, forTrade);
        }
        else
        {
            int k = InputIndex(t.Section);
            (string Item, int Count) slot = t.Section == "out" ? (m.Output?.Recipe.Item ?? "",
                    m.Output?.Count ?? 0) : k >= 0 && k < m.Inputs.Length ? (m.Inputs[k].Item, m.Inputs[k].Count) : ("", 0);
            if (slot.Count <= 0 || slot.Item != t.Record) return;
            int n = Math.Clamp(lift.Count, 1, slot.Count);
            if (data?.Items.Create(slot.Item, n) is not { } made) return;
            if (t.Section == "out") m.Output!.Count -= n;
            else
                m.Inputs[k].Count -= n;
            Hold(seat, lift, made, null, t.Section, 0, 0, forTrade);
        }
        world.Machines.Touch();
    }

    #endregion

    #region Place

    /// <summary>
    /// Where a held item is placed: the window's root inventory, the inventory holding the section (the worn bag's for
    /// <c>backpack_content</c>), the section's size in cells
    /// (0: one item whatever its footprint), and the window's character, container or machine.
    /// </summary>
    readonly record struct Target(Inventory Root, Inventory Grid, string Section, int Columns, int Rows, CharacterCold? Owner,
            Locks.Fixture? Container, Production.Machine? Machine)
    {
        /// <summary>
        /// The section of a mod's container it is (<see cref="ContainerSections"/>); null for the game's own.
        /// </summary>
        public ContainerSpot? Mod { get; init; }
    }

    /// <summary>
    /// A placement past its checks: the held item, its target and cell, the units the target's stack takes (<see cref="Inventory.LimitOf"/>), the
    /// trade it is part of (<see cref="Buy"/> / <see cref="Sell"/>, else none), whether it leaves its window and the item's death and stolen marks
    /// from before, which a refusal and the units staying on the mouse keep.
    /// </summary>
    readonly record struct Placing(World World, PlayerSeat Seat, HeldItem Held, ItemOwner Into, Target Target, int X, int Y, int Limit, bool Buy,
            bool Sell, Trading.TradeSystem? Trade, bool Changes, bool Death, StolenMark Mark);

    /// <summary>
    /// Places the held item (<c>FUN_140715560</c>, <b>Observed</b>): the section must take it
    /// (<see cref="InventoryCommands.SlotRefusal(string, ItemInstance, bool)"/>, a worn slot only what the owner's
    /// race may wear, a limited storage its items, a prosthetic slot a stump of its side); the cell is the drop's, moved inside the section (a
    /// footprint larger than the section is refused); two or more items under it refuse it; one locked on refuses it ("Item is locked in place.");
    /// one of the same kind in a grid is joined with it (<see cref="Combine"/>, even one that does not stack); in a trade or with a buy-back receipt
    /// a stack of its kind takes what it has room for (<see cref="Merge"/>); any other is swapped.
    /// Between the stock and the customer the units are capped to what the payer can afford and paid; a stolen item put on a stock that is no fence
    /// may get the seller caught. A refusal puts the item back.
    /// </summary>
    void Place(World world, PlayerSeat seat, PlaceHeld place)
    {
        if (seat.Held is not { } held) return;
        if (place.Into != held.From && place.Into.Holder != ItemHolder.Stock && !MayLeave(world, held))
        {
            ReturnHeldItem(world, seat);
            return;
        }
        bool machineSlot = place.Into.Holder == ItemHolder.Site && place.Section != "main";
        if (machineSlot && ContainerSections.Find(world, place.Into.Site, place.Section) is null)
        {
            PlaceInSlot(world, seat, held, place);
            return;
        }
        var into = place.Into;
        var item = held.Item;
        bool buy = held.From.Holder == ItemHolder.Stock && into.Holder != ItemHolder.Stock;
        bool sell = held.From.Holder != ItemHolder.Stock && into.Holder == ItemHolder.Stock;
        var trade = world.SystemOf<Trading.TradeSystem>();
        if (Reached(world, seat, held, place, buy, sell, trade) is not { } target)
        {
            ReturnHeldItem(world, seat);
            return;
        }
        if (Refusal(world, held, target, into) is { } refusal)
        {
            if (refusal.Length > 0) world.Post(seat.Faction, refusal);
            ReturnHeldItem(world, seat);
            return;
        }

        // Outside the grids an item lies as its record has it; a refusal below puts it back as it lay (ReturnHeldItem).
        if (!InventoryCommands.IsGridSection(target.Section)) item.Rotated = false;

        // Money moved out of another's window into the player's own becomes cats.
        if (item.ItemFunction == PlayerSystem.MoneyFunction && target.Owner is { IsPlayer: true }
                && !HeldItemTheft.FromPlayerWindow(world, seat, held) && !buy)
        {
            PlayerSystem.Cash(world, data, seat.Faction, item, item.Quantity);
            seat.Held = null;
            HeldItemTheft.LeftLoot(world, seat, held, item.Death);
            return;
        }

        if (Under(target, item, place, out int x, out int y) is not { Count: < 2 } under
            || under.Count == 0 && InventoryCommands.SectionFull(target.Grid, target.Section))
        {
            ReturnHeldItem(world, seat);
            return;
        }
        if (under is [var kept] && SwapRefusal(world, held, target, into, kept) is { } keeps)
        {
            // The item under it would come out in a swap: its section's mods keep it in.
            if (keeps.Length > 0) world.Post(seat.Faction, keeps);
            ReturnHeldItem(world, seat);
            return;
        }
        if (under is [{ LockedOn: true }])
        {
            world.Post(seat.Faction, "Item is locked in place.");
            ReturnHeldItem(world, seat);
            return;
        }
        if (into != held.From && HeldItemTheft.Caught(world, seat, held, Crime.CrimeSystem.TakeKind.Drag))
        {
            ReturnHeldItem(world, seat, caught: true);
            return;
        }

        // A slot (one item, or a mod slot of several) takes one unit.
        bool slot = target.Columns == 0 || ModSlots.IsMultiItem(target.Section);
        int limit = slot ? 1 : target.Grid.LimitOf(item);
        // Leaving its window for another owner's: no longer a death item, maybe stolen. Put back on a refusal; the units that stay on the mouse keep
        // the old marks.
        bool changes = into != held.From, death = item.Death;
        var mark = item.Mark;
        string? site = into.Holder == ItemHolder.Site ? into.Site : null;
        if (changes) (item.Death, item.Mark) = (false, HeldItemTheft.MarkFor(world, seat, held, target.Owner, overwrite: false, site));
        var p = new Placing(world, seat, held, into, target, x, y, limit, buy, sell, trade, changes, death, mark);
        if (under is [var other])
        {
            bool kind = !slot && InventoryCommands.Stackable(item, other);
            if (kind && !buy && !sell) Combine(in p, other);
            else if (kind && limit > 1) Merge(in p, other);
            else
                Swap(in p, other);
            return;
        }
        PutUnits(in p);
    }

    /// <summary>
    /// Whether the held item may go anywhere but the trader's stock and its own window: one lifted for a trade (<see cref="HeldItem.ForTrade"/>) once
    /// its character reaches the machine it lay in, as the original's drop asks (<c>FUN_140715560</c>); else posts "Out of trading range.".
    /// </summary>
    static bool MayLeave(World world, HeldItem held) => !held.ForTrade
        || world.SystemOf<Production.ProductionSystem>()?.Reach(world, held.Actor, held.From.Site, fromSite: true, out _) is not null;

    /// <summary>
    /// The machine a placement goes into when the held item's character reaches it, or when the item, lifted for a trade, lay in it; else null.
    /// </summary>
    static Production.Machine? MachineOf(World world, HeldItem held, ItemOwner into) => held.ForTrade && into == held.From
        ? world.Machines.Find(into.Site)
        : world.SystemOf<Production.ProductionSystem>()?.Reach(world, held.Actor, into.Site, fromSite: false, out _);

    /// <summary>
    /// The storage or bench grid of <paramref name="machine"/> as a target; null without one, or while it is shut.
    /// </summary>
    static Target? GridOf(Production.Machine? machine) => machine is { Storage: { } storage, Closed: false }
        ? new(storage, storage, "main", storage.Width, storage.Height, null, null, machine) : null;

    /// <summary>
    /// The target of a placement the trade and the item move's reach allow; null (the item goes back) when one refuses. The stock trades with its
    /// customer only: stock goes into the customer's windows, the customer's own items onto the stock; a player's other character window takes the
    /// trade over in reach, and the window of a machine of the player's trades as it is, whatever the held item's character reaches
    /// (<see cref="Trading.TradeSystem.TradesAt(World, PlayerSeat, string, bool)"/>). Between two player characters' windows the two must be in reach
    /// (<see cref="CharactersNear"/>).
    /// </summary>
    Target? Reached(World world, PlayerSeat seat, HeldItem held, PlaceHeld place, bool buy, bool sell, Trading.TradeSystem? trade)
    {
        var into = place.Into;
        CharacterId customer = CharacterId.None;
        if ((buy || sell) && trade?.OpenStock(world, seat, out customer) is null) return null;
        if ((buy || sell) && (buy ? into : held.From) is { Holder: ItemHolder.Site, Site: var building })
        {
            if (trade!.TradesAt(world, seat, building) is not { } machine) return null;

            return buy && place.Section == "main" && GroundBags.Find(world, building) is null ? GridOf(machine) : Resolve(world, seat, held, place);
        }

        if ((buy || sell) && !PassTrade(world, seat, trade!, buy ? into : held.From, ref customer)) return null;
        if (buy && into != ItemOwner.Of(customer) || sell && held.From != ItemOwner.Of(customer)
                || Resolve(world, seat, held, place) is not { } target)
            return null;
        if (!CharactersNear(world, seat, held.From, into)) return null;

        return target;
    }

    /// <summary>
    /// Whether a placement from one player character's window into another's, or between the open loot and a character other than its looter
    /// (<see cref="Carrying.CarrySystem.DragNear"/>), is within the item move's reach (<c>FUN_140715560</c>,
    /// <see cref="ItemMoveReach.CharactersNear"/>, "Out of trading range."); true for any other placement, which keeps its own rules (the looter's,
    /// containers, machines and the stock).
    /// </summary>
    bool CharactersNear(World world, PlayerSeat seat, ItemOwner from, ItemOwner into)
    {
        if (from.Holder != ItemHolder.Character || into.Holder != ItemHolder.Character || from.Character == into.Character) return true;

        var table = world.Characters;
        if (!table.TryResolveNext(from.Character, out int s) || !table.TryResolveNext(into.Character, out int t)) return true;
        if (world.SystemOf<Carrying.CarrySystem>()?.DragNear(world, seat, s, t) is { } near) return near;
        if (table.Cold(s) is not { IsPlayer: true } || table.Cold(t) is not { IsPlayer: true }) return true;

        return ItemMoveReach.CharactersNear(data, world, s, t);
    }

    /// <summary>
    /// The window section a placement goes into: a character window's grid, bag or slot, the stock, a container's or a storage machine's grid; null
    /// for any other.
    /// </summary>
    static Target? Resolve(World world, PlayerSeat seat, HeldItem held, PlaceHeld place)
    {
        var into = place.Into;
        switch (into.Holder)
        {
            case ItemHolder.Character:
                {
                    if (CharacterWindow(world, seat, into.Character, held.Actor, out var cold, putting: true) is not { } root) return null;
                    if (place.Section == "backpack_content")
                        return root.Backpack?.Contents is { } bag ? new(root, bag, place.Section, bag.Width, bag.Height, cold, null, null) : null;
                    if (place.Section == "main")
                        return new(root, root, place.Section, root.Width, root.Height, cold, null, null);
                    if (!InventoryCommands.IsEquipmentSection(place.Section) && !InventoryCommands.IsLimbSection(place.Section))
                        return null;
                    var (w, h) = InventoryCommands.IsSingleSlot(place.Section) ? (0, 0) : InventoryCommands.SectionSize(place.Section);
                    return new(root, root, place.Section, w, h, cold, null, null);
                }
            case ItemHolder.Stock:
                return place.Section == "main" && world.SystemOf<Trading.TradeSystem>()?.OpenStock(world,
                        seat, out var buyer) is { } stock && (buyer == held.Actor || held.From.Holder == ItemHolder.Site)
                    ? new(stock, stock, "main", stock.Width, stock.Height, null, null, null) : null;
            default:
                if (place.Section != "main") return SectionTarget(world, held, place);
                if (ContainerAccess.ContainerFor(world, into.Site, held.Actor, out var opener) is { } container)
                {
                    var grid = container.Contents!;
                    bool open = opener is not null && seat.OpenContainer == into.Site;
                    string section = GroundBags.IsKey(into.Site) ? "backpack_content" : "main";
                    return open ? new(grid, grid, section, grid.Width, grid.Height, null, container, null) : null;
                }

                return GridOf(MachineOf(world, held, into));
        }
    }

    /// <summary>
    /// A placement into a section of a mod's container (<see cref="ContainerSections"/>) by a character in its reach, as into a slot (0 x 0).
    /// Null for any other section, or out of reach.
    /// </summary>
    static Target? SectionTarget(World world, HeldItem held, PlaceHeld place)
    {
        if (ContainerSections.Find(world, place.Into.Site, place.Section) is not { } spot || !ContainerSections.Reached(world, spot, held.Actor))
            return null;

        return new(spot.Grid, spot.Grid, place.Section, 0, 0, null, spot.Fixture, null) { Mod = spot };
    }

    /// <summary>
    /// A player's character window trades when in reach of the trader, one other than the customer's taking the trade over; false (after "Out of
    /// trading range.") when it is too far.
    /// </summary>
    static bool PassTrade(World world, PlayerSeat seat, Trading.TradeSystem trade, ItemOwner window, ref CharacterId customer)
    {
        if (window.Holder != ItemHolder.Character) return true;
        if (!world.Characters.TryResolveNext(window.Character, out int w) || world.Characters.Cold(w) is not { IsPlayer: true })
            return true;
        if (!trade.TradeWith(world, seat, window.Character)) return false;
        customer = window.Character;
        return true;
    }

    /// <summary>
    /// The container whose main grid <paramref name="target"/> is, for the mods' rule of it (<see cref="ContainerSections.GridRefusal"/>, which
    /// answers only for a mod's container); null for any other target.
    /// </summary>
    static Locks.Fixture? ModGrid(Target target, ItemOwner into) =>
        into.Holder == ItemHolder.Site && target.Section == ContainerSections.MainGrid ? target.Container : null;

    /// <summary>
    /// Why <paramref name="kept"/>, the item under a placement that a swap would take out, stays in: the rules between human factions
    /// (<see cref="Factions.ClanShield.KeepsGoods"/>), or its mod container's rule for its section or its main grid; null when it may come out.
    /// </summary>
    static string? SwapRefusal(World world, HeldItem held, Target target, ItemOwner into, ItemInstance kept)
    {
        if (!held.ForTrade && Factions.ClanShield.KeepsGoods(world, held.Actor, into)) return "";
        if (target.Mod is { } spot) return ContainerSections.TakeRefusal(world, spot, kept, held.Actor);

        return ModGrid(target, into) is { } box ? ContainerSections.GridRefusal(world, into.Site, box, kept, held.Actor, StorageUse.Take) : null;
    }

    /// <summary>
    /// Why the target's section refuses the held item (posted unless empty), or null when it takes it. A section of a mod's container asks its
    /// mods instead of the game's slot rules (<see cref="ContainerSections.PutRefusal"/>); the main grid of one asks them first
    /// (<see cref="ContainerSections.GridRefusal"/>).
    /// </summary>
    string? Refusal(World world, HeldItem held, Target target, ItemOwner into)
    {
        var item = held.Item;
        if (target.Mod is { } spot) return ContainerSections.PutRefusal(world, spot, item, held.Actor);
        if (ModGrid(target, into) is { } box && ContainerSections.GridRefusal(world, into.Site, box, item, held.Actor, StorageUse.Put) is { } no)
            return no;

        string? refusal = InventoryCommands.SlotRefusal(target.Section, item,
                item.WearableBy(WearAsks.Of(target.Owner, item.Record, target.Section)));
        if (refusal is null && InventoryCommands.SectionClosedFor(target.Owner, target.Section, item))
            refusal = "Can't wear that item.";
        if (refusal is null && target.Section == "main"
                && InventoryCommands.MainClosed(target.Owner)) refusal = "";   // a live animal's grid (the original leaves it out of the window)
        if (refusal is null && target.Machine is { Data.IsStorage: true } storage && !storage.Data.TakesByHand(item.Record, item.Type))
            refusal = "Invalid container type.";
        if (refusal is null && target.Machine is { } machine && !InventoryCommands.KeptIn(machine.Data.Id, item))
            refusal = "Invalid container type.";
        if (refusal is null && target.Section == "backpack_content" && !InventoryCommands.FitsInBag(item, target.Root.Backpack))
            refusal = "Invalid container type.";
        if (refusal is null && target.Container is { } container && !ContainerAccess.Takes(world, data?.Db, into.Site, container, item))
            refusal = "Invalid container type.";
        if (refusal is null && InventoryCommands.LimbSlotOf(target.Section) is >= 0 and var limbSlot)
            refusal = LimbRefusal(target, item, limbSlot);
        return refusal;
    }

    /// <summary>
    /// Why prosthetic slot <paramref name="limbSlot"/> refuses the item, or null when it takes it: another side's (or no) prosthetic gets "Invalid
    /// container type." (the section's type 50 + slot against the item's <c>slot</c>, <c>FUN_14074bc30</c>); a slot without a stump or a fitted
    /// prosthetic is disabled in the original and takes no drop, so it refuses silently.
    /// </summary>
    string? LimbRefusal(Target target, ItemInstance item, int limbSlot)
    {
        if (data?.Items.Limb(item.Record)?.LimbSlot != limbSlot) return "Invalid container type.";
        if (target.Owner?.Medical?.LimbPart(limbSlot) is not { Limb: Bodies.LimbState.Stump or Bodies.LimbState.Replaced }) return "";
        return null;
    }

    /// <summary>
    /// The items under the held item in the target's section (a slot: whatever is in it) at the cell it lands at; null (the item goes back) when
    /// its footprint is larger than the section.
    /// </summary>
    static List<ItemInstance>? Under(Target target, ItemInstance item, PlaceHeld place, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (target.Columns == 0) return target.Grid.Items.Where(i => i.Section == target.Section).ToList();
        if (item.Width > target.Columns || item.Height > target.Rows) return null;
        x = Math.Clamp(place.X, 0, target.Columns - item.Width);
        y = Math.Clamp(place.Y, 0, target.Rows - item.Height);
        int cx = x, cy = y;
        return target.Grid.Items.Where(i => i.Section == target.Section && cx < i.X + i.Width && i.X < cx + item.Width && cy < i.Y + i.Height
                && i.Y < cy + item.Height).ToList();
    }

    /// <summary>
    /// Puts the placement's old marks back on <paramref name="i"/>.
    /// </summary>
    static void Undo(in Placing p, ItemInstance i) => (i.Death, i.Mark) = (p.Death, p.Mark);

    /// <summary>
    /// A refused placement: the old marks back on the held item, and it goes back.
    /// </summary>
    void Refuse(in Placing p)
    {
        Undo(in p, p.Held.Item);
        ReturnHeldItem(p.World, p.Seat);
    }

    /// <summary>
    /// The units the trade lets through (all of them outside a trade); 0: refused, put back.
    /// </summary>
    static int Exchange(in Placing p, int units, bool all)
    {
        var world = p.World;
        var item = p.Held.Item;
        if (!p.Buy && !p.Sell) return units;
        if (item.Contents is { Items.Count: > 0 })
        {
            world.Post(p.Seat.Faction, Trading.TradeSystem.BagNotEmpty);
            return 0;
        }
        if (p.Sell && p.Trade!.CaughtSelling(world, p.Seat, item, machine: p.Held.From.Holder == ItemHolder.Site)) return 0;
        int k = p.Trade!.AffordHeld(world, p.Seat, item, units, p.Sell);
        if (all && k is > 0 && k < units)
        {
            world.Post(p.Seat.Faction, p.Sell ? "The shopkeeper can't afford that." : "You can't afford that.");
            return 0;
        }
        return k;
    }

    /// <summary>
    /// The held item onto the one stack of its kind under it: what the stack has room for (a full stack takes nothing and the item stays on the
    /// mouse), paid in a trade; the merged stack lies at the drop's cell.
    /// </summary>
    void Merge(in Placing p, ItemInstance other)
    {
        var (world, seat, held, target) = (p.World, p.Seat, p.Held, p.Target);
        var item = held.Item;
        bool buy = p.Buy, sell = p.Sell;
        int room = Math.Min(p.Limit - other.Quantity, item.Quantity);
        if (room <= 0)
        {
            Undo(in p, item);   // a full stack: the item stays on the mouse
            return;
        }
        int n = Exchange(in p, room, all: false);
        if (n <= 0)
        {
            Refuse(in p);
            return;
        }
        // The moved units' receipt joins the stack's: a deal's new one, else their own.
        var coming = buy || sell ? p.Trade!.PayHeld(world, seat, item, n, sell) : item.Buyback?.Take(n);
        InventoryCommands.Merge(other, item, n, coming);
        // The merged stack lies at the drop's cell.
        (other.X, other.Y) = (p.X, p.Y);
        if (item.Quantity <= 0) seat.Held = null;
        else
            Undo(in p, item);
        if (buy || sell) p.Trade!.ReportHeld(world);
        if (p.Changes) HeldItemTheft.LeftLoot(world, seat, held, p.Death);
        if (p.Changes) HeldItemTheft.ReportTake(world, seat, held, n, caught: false);
        Touched(world, held, target);
    }

    /// <summary>
    /// A swap: the held item takes the other's place, the other goes onto the mouse.
    /// </summary>
    void Swap(in Placing p, ItemInstance other)
    {
        var (world, seat, held, target) = (p.World, p.Seat, p.Held, p.Target);
        var item = held.Item;
        bool buy = p.Buy, sell = p.Sell;
        if (item.Quantity > p.Limit || Exchange(in p, item.Quantity, all: true) <= 0)
        {
            Refuse(in p);
            return;
        }
        if (buy || sell) item.Buyback = p.Trade!.PayHeld(world, seat, item, item.Quantity, sell);
        target.Grid.Items.Remove(other);
        if (InventoryCommands.LimbSlotOf(target.Section) is >= 0 and var fitted)
            target.Owner?.Medical?.RemoveReplacement(fitted);
        Put(target, item, p.X, p.Y);
        HoldOther(in p, other);
        if (buy || sell) p.Trade!.ReportHeld(world);
        if (p.Changes) HeldItemTheft.LeftLoot(world, seat, held, p.Death);
        if (p.Changes) HeldItemTheft.ReportTake(world, seat, held, item.Quantity, caught: false);
        Touched(world, held, target);
    }

    /// <summary>
    /// The held item onto one of its kind outside a trade (<c>FUN_140715560</c> with the stack join <c>FUN_14075e220</c>, <b>Verified</b> by
    /// decompile): the held units past the stack limit are split off first (<c>FUN_14070f240</c>); the rest and the other pool their units and
    /// charges (<see cref="InventoryCommands.Join"/>), lying at the drop's cell with the units up to the limit, full ones when it is cut there; what
    /// is left of the other, with the partly used unit, goes onto the mouse, and the split-off units then go back where they came from
    /// (<c>FUN_14070d860</c>), else they stay on the mouse. So a full stack, or an item that does not stack, takes the held item's charges: two
    /// half-used first aid kits make one full kit.
    /// </summary>
    void Combine(in Placing p, ItemInstance other)
    {
        var (world, seat, held, target) = (p.World, p.Seat, p.Held, p.Target);
        var item = held.Item;
        int placed = Math.Min(p.Limit, item.Quantity);
        var unit = Part(item, placed);
        bool rest = !ReferenceEquals(unit, item);
        InventoryCommands.Join(unit, other, p.Limit);

        target.Grid.Items.Remove(other);
        Put(target, unit, p.X, p.Y);

        // The split-off units keep their old marks: they go back, or stay on the mouse.
        if (rest) Undo(in p, item);
        if (other.Quantity > 0)
        {
            if (rest) ReturnHeldItem(world, seat);
            HoldOther(in p, other);
        }
        else if (!rest) seat.Held = null;

        if (p.Changes) HeldItemTheft.LeftLoot(world, seat, held, p.Death);
        if (p.Changes) HeldItemTheft.ReportTake(world, seat, held, placed, caught: false);
        Touched(world, held, target);
    }

    /// <summary>
    /// Puts <paramref name="other"/>, taken out of the placement's window, onto the mouse; out of a machine the placement went into by the trade, it is
    /// lifted for the trade too.
    /// </summary>
    static void HoldOther(in Placing p, ItemInstance other) => p.Seat.Held = new HeldItem
    {
        Item = other,
        From = p.Into,
        Grid = p.Target.Root,
        Section = other.Section,
        X = other.X,
        Y = other.Y,
        Rotated = other.Rotated,
        Actor = p.Held.Actor,
        ForTrade = p.Target.Machine is not null && (p.Buy || p.Held.ForTrade),
    };

    /// <summary>
    /// The held item onto free cells: the units the section's stack and the trade let through, the rest staying on the mouse.
    /// </summary>
    void PutUnits(in Placing p)
    {
        var (world, seat, held, target) = (p.World, p.Seat, p.Held, p.Target);
        var item = held.Item;
        bool buy = p.Buy, sell = p.Sell;
        int n = Exchange(in p, Math.Min(p.Limit, item.Quantity), all: false);
        if (n <= 0)
        {
            Refuse(in p);
            return;
        }
        var receipt = buy || sell ? p.Trade!.PayHeld(world, seat, item, n, sell) : null;
        var unit = Part(item, n);
        if (buy || sell) unit.Buyback = receipt;
        Put(target, unit, p.X, p.Y);
        if (ReferenceEquals(unit, item)) seat.Held = null;
        else
            Undo(in p, item);
        if (buy || sell) p.Trade!.ReportHeld(world);
        if (p.Changes) HeldItemTheft.LeftLoot(world, seat, held, p.Death);
        if (p.Changes) HeldItemTheft.ReportTake(world, seat, held, n, caught: false);
        Touched(world, held, target);
    }

    /// <summary>
    /// Puts an item into the target's section at (<paramref name="x"/>, <paramref name="y"/>); a prosthetic is fitted on its stump.
    /// </summary>
    void Put(Target target, ItemInstance item, int x, int y)
    {
        (item.Section, item.X, item.Y) = (target.Section, x, y);
        target.Grid.Items.Add(item);
        if (InventoryCommands.LimbSlotOf(target.Section) >= 0 && target.Owner?.Medical is { } medical && data?.Items.Limb(item.Record) is { } limb)
        {
            medical.FitReplacement(limb, item, item.LimbDamage, item.LimbWear, item.LimbStun);
            (item.LimbDamage, item.LimbWear, item.LimbStun) = (0, 0, 0);
        }
    }

    /// <summary>
    /// After a placement: a worn section re-dresses its character; a machine or container's window is redrawn.
    /// </summary>
    void Touched(World world, HeldItem held, Target target)
    {
        if (target.Owner is { } given) Population.NpcRedress.Given(world, given);
        if (target.Owner is { } owner && (InventoryCommands.IsEquipmentSection(target.Section) || InventoryCommands.IsLimbSection(target.Section)))
            _assembly?.RefreshEquipment(owner);
        if (target.Container is not null || target.Machine is not null || held.From.Holder == ItemHolder.Site)
            world.Machines.Touch();
    }

    /// <summary>
    /// The held item onto a machine's input slot (<c>in1</c>, <c>in2</c>): the input of its record takes what it has room for, the rest stays on the
    /// mouse; the output (<c>out</c>) takes nothing (the original's section named "out" refuses every item). The trader's stock is bought into it,
    /// as many units as the player can afford, when the machine trades with the open trade (<c>FUN_140715560</c> treats every section alike). A
    /// refusal puts it back.
    /// </summary>
    void PlaceInSlot(World world, PlayerSeat seat, HeldItem held, PlaceHeld place)
    {
        var item = held.Item;
        int k = InputIndex(place.Section);
        bool buy = held.From.Holder == ItemHolder.Stock;
        var trade = buy ? world.SystemOf<Trading.TradeSystem>() : null;
        var machine = buy ? trade?.TradesAt(world, seat, place.Into.Site) : MachineOf(world, held, place.Into);
        if (machine is not { } m || k < 0 || k >= m.Inputs.Length)
        {
            ReturnHeldItem(world, seat);
            return;
        }
        if (!m.Inputs[k].Takes(item.Record))
        {
            world.Post(seat.Faction, "Invalid container type.");
            ReturnHeldItem(world, seat);
            return;
        }
        int n = Math.Min(m.Inputs[k].Recipe.Capacity - m.Inputs[k].Count, item.Quantity);
        if (n > 0 && trade is not null) n = trade.AffordHeld(world, seat, item, n, sell: false);
        if (n <= 0)
        {
            ReturnHeldItem(world, seat);
            return;
        }
        bool death = item.Death;
        trade?.PayHeld(world, seat, item, n, sell: false);
        m.Inputs[k].Count += n;
        if (ReferenceEquals(Part(item, n), item)) seat.Held = null;
        trade?.ReportHeld(world);
        if (place.Into != held.From) HeldItemTheft.LeftLoot(world, seat, held, death);
        world.Machines.Touch();
    }

    #endregion

    #region Give and drop

    /// <summary>
    /// Gives the held item to a character (<c>FUN_1407136a0</c>): someone other than its window's owner, within <see cref="GiveRange"/>
    /// (<see cref="StealRange"/> for a non-player window's item; "Out of trading range."), added where it fits in its inventory
    /// (<see cref="Inventory.Add"/>; a live animal's worn bag only, <see cref="InventoryCommands.MainClosed"/>), else in a free slot that takes it.
    /// Nothing fits: "No room for that item." and it goes back; what does not fit stays on the mouse. Stock is not given away.
    /// </summary>
    void Give(World world, PlayerSeat seat, GiveHeld give)
    {
        if (seat.Held is not { } held) return;
        var table = world.Characters;
        if (held.From.Holder == ItemHolder.Stock || held.From == ItemOwner.Of(give.Target) || !table.TryResolveNext(give.Target, out int s)
                || table.Cold(s) is not { Inventory: { } into } taker
                || (held.From.Holder != ItemHolder.Nowhere && (!taker.IsPlayer || !seat.Faction.Includes(taker)))
                || !MayLeave(world, held) || !Reaches(world, seat, held, s))
        {
            ReturnHeldItem(world, seat);
            return;
        }
        if (HeldItemTheft.Caught(world, seat, held, Crime.CrimeSystem.TakeKind.Give))
        {
            ReturnHeldItem(world, seat, caught: true);
            return;
        }
        var item = held.Item;
        bool death = item.Death;
        var mark = item.Mark;
        int before = item.Quantity;
        (item.Death, item.Mark) = (false, HeldItemTheft.MarkFor(world, seat, held, taker, overwrite: true));
        // A whole stack that fits goes in as the item itself, its quantity unchanged: only the result tells it apart from nothing fitting. A live
        // animal's shut grid takes nothing (InventoryCommands.MainClosed), only its worn bag does: food given to a bagless dog is "No room for that
        // item." in the original. Engine choice, as a pick-up: what no grid takes goes into a free slot that takes it (a polearm fits no grid, only
        // the back slot).
        bool all = InventoryCommands.AddOrEquip(into, item, taker, out bool worn);
        if (!all && item.Quantity == before)
        {
            (item.Death, item.Mark) = (death, mark);
            world.Post(seat.Faction, "No room for that item.");
            ReturnHeldItem(world, seat);
            return;
        }
        if (all) seat.Held = null;
        else
            (item.Death, item.Mark) = (death, mark);
        if (worn) _assembly?.RefreshEquipment(taker);
        HeldItemTheft.LeftLoot(world, seat, held, death);
        HeldItemTheft.ReportTake(world, seat, held, all ? before : before - item.Quantity, caught: false);
        if (held.From.Holder == ItemHolder.Site) world.Machines.Touch();
    }

    /// <summary>
    /// Whether a give of the held item reaches the character in slot <paramref name="s"/>: within <see cref="GiveRange"/> of its window's character
    /// or its holder (<see cref="StealRange"/> for a non-player window's item; "Out of trading range."), false when neither is about. An item made on
    /// the mouse (<see cref="ItemOwner.Nowhere"/>) is at no one's side, so it reaches anyone.
    /// </summary>
    static bool Reaches(World world, PlayerSeat seat, HeldItem held, int s)
    {
        if (held.From.Holder == ItemHolder.Nowhere) return true;
        if (Beside(world, held) is not var (from, _)) return false;

        var at = world.Characters.Next[s].Position;
        float reach = HeldItemTheft.FromPlayerWindow(world, seat, held) ? GiveRange : StealRange;
        if (Vector2.Distance(new(from.X, from.Z), new(at.X, at.Z)) <= reach) return true;

        world.Post(seat.Faction, "Out of trading range.");
        return false;
    }

    /// <summary>
    /// Drops the held item on the ground (<c>FUN_1407136a0</c>): out of the player's own windows (a character of the player's faction, a machine, a
    /// container of the player's faction), and with <see cref="World.DropFromLoot"/> (Meitou) out of an open character loot window too
    /// (<see cref="DropLoot"/>); otherwise it goes back, as the game sends back anything from a non-player window. It lands where
    /// <see cref="DropSpot"/> says, turned at random.
    /// </summary>
    void DropHeldItem(World world, PlayerSeat seat)
    {
        if (seat.Held is not { } held) return;

        bool own = HeldItemTheft.FromPlayerWindow(world, seat, held);
        bool loot = !own && world.DropFromLoot && held.From.Holder == ItemHolder.Character;
        if (!own && !loot || DropSpot(world, held) is not var (at, slot))
        {
            ReturnHeldItem(world, seat);
            return;
        }

        if (loot)
        {
            DropLoot(world, seat, held, at, slot);
            return;
        }

        seat.Held = null;
        Ground(world, held.Item, at, slot);
    }

    /// <summary>
    /// Drops the held item out of a non-player character's loot window (<see cref="World.DropFromLoot"/>) as other loot takes go: the pickpocket
    /// roll (caught, it goes back), the theft mark, the death-item flag cleared and a downed body butchered for it, and the goods-taken report.
    /// </summary>
    void DropLoot(World world, PlayerSeat seat, HeldItem held, Vector3 at, int slot)
    {
        if (HeldItemTheft.Caught(world, seat, held, Crime.CrimeSystem.TakeKind.Drag))
        {
            ReturnHeldItem(world, seat, caught: true);
            return;
        }

        TakeToGround(world, seat, held, at, slot, caught: false);
    }

    /// <summary>
    /// The held item leaves another's window for the ground: the theft mark, the death-item flag cleared and a downed body butchered for it, and the
    /// goods-taken report (one that <paramref name="caught"/> the thief was made with the roll).
    /// </summary>
    static void TakeToGround(World world, PlayerSeat seat, HeldItem held, Vector3 at, int slot, bool caught)
    {
        var item = held.Item;
        bool death = item.Death;
        int units = item.Quantity;
        (item.Death, item.Mark) = (false, HeldItemTheft.MarkForDrop(world, held));
        seat.Held = null;
        Ground(world, item, at, slot);

        HeldItemTheft.LeftLoot(world, seat, held, death, fell: true);
        if (!caught) HeldItemTheft.ReportTake(world, seat, held, units, caught: false);
    }

    /// <summary>
    /// The held item falls to the ground because its window has no room left to take it back (something swapped in lies in its place). Out of
    /// another's window it is a take with <see cref="World.DropFromLoot"/> (Meitou), or a swap would rob a full inventory unseen: rolled, marked and
    /// reported as <see cref="DropLoot"/>, but it falls even when the thief is caught, for nothing holds it. One already <paramref name="caught"/>
    /// with it is not rolled and reported again. Off, it just falls, as in the original.
    /// </summary>
    static void FallOut(World world, PlayerSeat seat, HeldItem held, bool caught)
    {
        if (DropSpot(world, held) is not var (at, slot)) return;

        if (!world.DropFromLoot || HeldItemTheft.FromPlayerWindow(world, seat, held))
        {
            Ground(world, held.Item, at, slot);
            return;
        }

        TakeToGround(world, seat, held, at, slot, caught || HeldItemTheft.Caught(world, seat, held, Crime.CrimeSystem.TakeKind.Drag));
    }

    /// <summary>
    /// Where a held item lands on the ground, with the slot of the character it lands by (its holder's for a building's window), null when none is
    /// about. The window's owner drops it (<b>Verified</b>: <c>FUN_1407136a0</c>, and the way back to its origin <c>FUN_14070d860</c> when nothing
    /// takes it, call the owner's <c>dropItem</c>): a building's machine or container at its own origin, on the floor there
    /// (<c>UseableStuff::dropItem</c> <c>FUN_14054e630</c>: the floor's height under the origin raised 30, plus 1; Meitou <see cref="AtBuilding"/>),
    /// so a crop dragged out of a farm lies in the middle of the field (#2783); a character's window, a bag lying on the ground or a mod's container
    /// (which the engine does not place) <see cref="Beside"/> the character.
    /// </summary>
    static (Vector3 At, int Slot)? DropSpot(World world, HeldItem held)
    {
        if (held.From.Holder != ItemHolder.Site || AtBuilding(world, held.From.Site) is not { } at) return Beside(world, held);

        return (at, world.Characters.TryResolveNext(held.Actor, out int actor) ? actor : 0);
    }

    /// <summary>
    /// Where an item put down out of building <paramref name="site"/>'s window lies (<see cref="Construction.ConstructionSystem.ItemSpot"/> of its
    /// origin): a player's site, a town's container, or a machine's site (a town seat or work building, a rock, a training dummy); null for a bag
    /// on the ground, a mod's container, or none.
    /// </summary>
    static Vector3? AtBuilding(World world, string site)
    {
        if (GroundBags.IsKey(site) || ContainerSources.Find(world, site) is not null) return null;
        var placed = world.Buildings.Find(site);
        if (placed is null && world.Fixtures.Find(site) is { Contents: not null } box)
            return Construction.ConstructionSystem.ItemSpot(world, box.Position, furniture: true);

        var building = placed ?? world.SystemOf<Production.ProductionSystem>()?.MachineSite(world, site);
        return building is null ? null : Construction.ConstructionSystem.ItemSpot(world, building.Position, building.Parent is not null);
    }

    /// <summary>
    /// Ahead of the held item's window's character (engine choice: its feet, <see cref="AheadOf"/>), else of its holder, with that character's
    /// slot; null when neither is about. Also where a give's reach is measured from (<see cref="Reaches"/>).
    /// </summary>
    static (Vector3 At, int Slot)? Beside(World world, HeldItem held)
    {
        var table = world.Characters;
        int s = held.From.Holder == ItemHolder.Character && table.TryResolveNext(held.From.Character,
                out int o) ? o : table.TryResolveNext(held.Actor, out int a) ? a : -1;
        return s < 0 ? null : (AheadOf(world, s), s);
    }

    /// <summary>
    /// How far ahead of a character an item it drops lands, and the most its ground may differ in height from the character's there (engine
    /// choices).
    /// </summary>
    const float DropReach = 3, DropStep = 4;

    /// <summary>
    /// The ground ahead of a character where an item it drops lands: <see cref="DropReach"/> units ahead, nearer (to its feet) while the spot is
    /// not one it could stand on at about its own height. Past the edge of a walkway or against a wall the height there is the ground far below or
    /// the wall's top, and the item was out of sight and reach.
    /// </summary>
    static Vector3 AheadOf(World world, int slot)
    {
        ref var hot = ref world.Characters.Next[slot];
        var ahead = new Vector3(StrictMathF.Sin(hot.Yaw), 0, StrictMathF.Cos(hot.Yaw));
        for (float reach = DropReach; reach > 0; reach -= 0.5f)
        {
            var at = hot.Position + ahead * reach;
            if (!world.Walkability.TryStand(at.X, at.Z, hot.Position.Y, out float y) || MathF.Abs(y - hot.Position.Y) > DropStep) continue;

            at.Y = y;
            return at;
        }

        return hot.Position;
    }

    /// <summary>
    /// Drops an item the character wore in front of it (<c>FUN_1405ca740</c>, character vtable slot 53: the item is placed ahead of the character and
    /// leaves its inventory).
    /// </summary>
    internal static void DropAhead(World world, int slot, ItemInstance item) => Ground(world, item, AheadOf(world, slot), slot);

    /// <summary>
    /// An item on the ground, turned at random (the original's physics tumbles it) by a roll of the character and the tick.
    /// </summary>
    static void Ground(World world, ItemInstance item, Vector3 at, int slot)
    {
        item.Section = "main";
        float yaw = Rng.Float(Rng.Hash(world.Seed, (ulong)slot, RngPurpose.Loot, (ulong)world.Tick)) * MathF.Tau;
        world.GroundItems.Drop(item, at, yaw);
    }

    #endregion

    #region Return

    /// <summary>
    /// Puts the held item back (<c>FUN_14070d860</c>, <b>Observed</b>): into its old place when that is still free (a prosthetic refitted on its
    /// stump), else wherever its window's inventory takes it (<see cref="Inventory.Add"/>; a live animal's worn bag only), else after arranging that
    /// inventory (<see cref="InventoryCommands.Arrange"/>), else onto the ground. A machine slot's units go back into the slot. An item from
    /// <see cref="ItemOwner.Nowhere"/> is deleted. <paramref name="caught"/>: it goes back because its thief was caught taking it.
    /// </summary>
    internal void ReturnHeldItem(World world, PlayerSeat seat, bool caught = false)
    {
        if (seat.Held is not { } held) return;
        seat.Held = null;
        if (held.From.Holder == ItemHolder.Nowhere) return;   // made on the mouse: it has no place to go back to and is deleted

        var item = held.Item;
        item.Rotated = held.Rotated;   // as it lay, so its old cell takes it
        if (held.Grid is not { } root)
        {
            ReturnToMachine(world, held, item);
            return;
        }
        var table = world.Characters;
        var owner = held.From.Holder == ItemHolder.Character && table.TryResolveNext(held.From.Character, out int s) ? table.Cold(s) : null;
        if (held.From.Holder == ItemHolder.Site) world.Machines.Touch();
        var grid = held.From.Holder == ItemHolder.Character && held.Section == "backpack_content" ? root.Backpack?.Contents : root;
        if (grid is not null && BackInPlace(world, grid, held, item, owner))
        {
            if (owner is not null && (InventoryCommands.IsEquipmentSection(held.Section) || InventoryCommands.IsLimbSection(held.Section)))
                _assembly?.RefreshEquipment(owner);
            return;
        }

        if (held.From.Holder == ItemHolder.Stock && Trading.ShopView.Put(root, item)) return;

        if (held.From.Holder == ItemHolder.Site && ContainerSections.Find(world, held.From.Site, held.Section) is not null)
        {
            ReturnFromSection(world, held, item, root);
            return;
        }

        if (held.From.Holder == ItemHolder.Site && held.Section == "backpack_content")
        {
            if (root.AddTo("backpack_content", item)
                || InventoryCommands.ArrangeSection(world, root, "backpack_content", held.From, InventoryArrangeReason.MakeRoom)
                && root.AddTo("backpack_content", item))
                return;
            FallOut(world, seat, held, caught);
            return;
        }

        // A live animal's shut grid takes nothing back (InventoryCommands.MainClosed): an item swapped out of its bag goes back into the bag, and
        // only the bag is arranged for room. A bag that is not empty never goes inside it (engine choice, the bag-in-bag rule): it drops.
        bool shut = InventoryCommands.MainClosed(owner);
        bool canAdd = !shut || item.Contents is not { Items.Count: > 0 };
        if (canAdd && root.Add(item, shut)) return;
        if (canAdd && MakeRoom(world, root, held.From, shut) && root.Add(item, shut)) return;
        FallOut(world, seat, held, caught);
    }

    /// <summary>
    /// A held item out of a section of a mod's container whose place there is taken (the item a swap took out, engine choice): into the
    /// inventory of the character that holds it, else the container's main grid, else onto the ground.
    /// </summary>
    static void ReturnFromSection(World world, HeldItem held, ItemInstance item, Inventory root)
    {
        var table = world.Characters;
        if (table.TryResolveNext(held.Actor, out int a) && table.Cold(a) is { Inventory: { } own } actor
            && own.Add(item, InventoryCommands.MainClosed(actor)))
        {
            return;
        }

        if (root.Add(item)) return;
        if (DropSpot(world, held) is var (at, slot)) Ground(world, item, at, slot);
    }

    /// <summary>
    /// Arranges the held item's inventory for room (only its worn bag when the main grid is <paramref name="shut"/>).
    /// </summary>
    static bool MakeRoom(World world, Inventory root, ItemOwner from, bool shut) =>
        InventoryCommands.Arrange(world, root, from, InventoryArrangeReason.MakeRoom, shut ? true : null);

    /// <summary>
    /// A held item that came from no inventory back into its machine's slot, crafted list or output; onto the ground when none takes it.
    /// </summary>
    static void ReturnToMachine(World world, HeldItem held, ItemInstance item)
    {
        if (world.Machines.Find(held.From.Site) is { } m)
        {
            int k = InputIndex(held.Section);
            bool back = true;
            if (held.Section == "out" && m.Craft is { } craft)
                craft.Done.Insert(Math.Clamp(held.X, 0, craft.Done.Count), item);
            else if (held.Section == "out" && m.Output is { } output && output.Recipe.Item == item.Record)
                output.Count += item.Quantity;
            else if (k >= 0 && k < m.Inputs.Length && m.Inputs[k].Item == item.Record && !m.Inputs[k].Idle)
                m.Inputs[k].Count += item.Quantity;
            else if (k >= 0 && k < m.Inputs.Length && m.Craft is not null)
                m.Inputs[k].AddStray(item.Record, item.Quantity);
            else
                back = false;
            world.Machines.Touch();
            if (back) return;
        }
        if (DropSpot(world, held) is var (spot, slot)) Ground(world, item, spot, slot);
    }

    /// <summary>
    /// The held item into its old place: a free slot (a prosthetic on its stump), or its old cell when it is free and its stack fits there.
    /// </summary>
    bool BackInPlace(World world, Inventory grid, HeldItem held, ItemInstance item, CharacterCold? owner)
    {
        string section = held.Section;
        bool modSection = held.From.Holder == ItemHolder.Site && ContainerSections.Find(world, held.From.Site, section) is not null;
        if (InventoryCommands.LimbSlotOf(section) is >= 0 and var limbSlot)
        {
            if (owner?.Medical is not { } medical || data?.Items.Limb(item.Record) is not { } limb
                    || medical.LimbPart(limbSlot) is not { Limb: Bodies.LimbState.Stump }
                || grid.Items.Exists(i => i.Section == section)) return false;
            medical.FitReplacement(limb, item, item.LimbDamage, item.LimbWear, item.LimbStun);
            (item.LimbDamage, item.LimbWear, item.LimbStun) = (0, 0, 0);
        }
        else if (modSection || InventoryCommands.IsSingleSlot(section))
        {
            if (grid.Items.Exists(i => i.Section == section)) return false;
        }
        else
        {
            var (w, h) = InventoryCommands.IsEquipmentSection(section) ? InventoryCommands.SectionSize(section) : (grid.Width, grid.Height);
            if (held.X < 0 || held.Y < 0 || held.X + item.Width > w || held.Y + item.Height > h || item.Quantity > grid.LimitOf(item)
                || !grid.IsFree(section, held.X, held.Y, item.Width, item.Height)) return false;
        }
        (item.Section, item.X, item.Y) = (section, held.X, held.Y);
        grid.Items.Add(item);
        return true;
    }

    /// <summary>
    /// Each tick: the held item goes back when its window is gone (the loot, trade or container closed, its character gone) or its holder is gone, or
    /// down while working another's window. A downed player character's own items still move (<b>Observed</b> in the original by a player, #329),
    /// and so does stock lifted by a knocked-out (not dead) customer while the trade stays open with them (<c>TradeSystem.OpenStock</c>). An item
    /// from <see cref="ItemOwner.Nowhere"/> has no window here: the interface deletes it when the window that made it closes.
    /// </summary>
    internal void KeepHeld(World world, PlayerSeat seat)
    {
        if (seat.Held is not { } held || held.From.Holder == ItemHolder.Nowhere) return;
        var table = world.Characters;
        bool own = held.From == ItemOwner.Of(held.Actor);
        bool stock = held.From.Holder == ItemHolder.Stock;
        bool keep = table.TryResolveNext(held.Actor, out int a) && table.Cold(a) is { } actor && (own
                || actor.Medical is not { Incapacitated: true } || (stock && actor.Medical is not { Dead: true })) && held.From.Holder switch
        {
            ItemHolder.Character => CharacterWindow(world, seat, held.From.Character, held.Actor, out _) is not null,
            ItemHolder.Stock => ReferenceEquals(world.SystemOf<Trading.TradeSystem>()?.OpenStock(world, seat, out _), held.Grid),
            _ => seat.OpenContainer == held.From.Site || world.Machines.Find(held.From.Site) is not null
                || ContainerSections.Find(world, held.From.Site, held.Section) is not null,
        };
        if (!keep) ReturnHeldItem(world, seat);
    }

    #endregion
}
