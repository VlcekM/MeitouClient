using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// The inventory windows (docs/game/ui-screens.md section 6): the characters' and containers' windows, and the item held with the mouse between them.
/// </summary>
sealed class InventoryWindows(PlayerInterface player)
{
    // Holding an item with the mouse (docs/game/ui-screens.md section 6 "Holding an item"; the original's <c>MouseInventory</c>,
    // <c>FUN_14070e640</c>): a left press on an item lifts it (LiftItem: one unit of a stack, the whole stack with Shift or Ctrl; see LiftCount for
    // Meitou's stack splitting); the release places
    // it where the pointer is when the pointer moved since the press, otherwise it stays on the mouse and the next press places it. The item lives in
    // the world (WorldSnapshot.Held); the interface draws what it expects until the world has applied its command.
    /// <summary>
    /// The held item as drawn: the world's, or what the interface expects while its last held command is on its way (<see cref="HeldSerial"/>).
    /// </summary>
    internal HeldItemView? Held;

    /// <summary>
    /// Where the pointer holds the item: its offset from the item's top-left corner, in cells (at least half a cell inside the footprint,
    /// <c>FUN_140713560</c>).
    /// </summary>
    Vector2 _heldGrab;

    /// <summary>
    /// The serial of the held command the world has not applied yet (0: none), when it was sent, and the last serial used.
    /// </summary>
    internal long HeldSerial, HeldSentAt, HeldCounter;

    /// <summary>
    /// The item just put on a window's cell, drawn there until the world shows it (<see cref="HeldSerial"/> is answered): a replica's echo of the
    /// placement (<see cref="ClientSession.Predicts"/>), which the round trip would leave without the item. Null: none.
    /// </summary>
    internal PlacedItem? Placed;

    /// <summary>
    /// The held item as it was put down, and the cells it covers on the screen.
    /// </summary>
    internal readonly record struct PlacedItem(HeldItemView View, UiRect Area, UiRect? Clip);

    /// <summary>
    /// Where the press that lifted the held item was, while the button is down (null otherwise).
    /// </summary>
    internal Vector2? LiftPress;

    /// <summary>
    /// The item cell a whole-stack lift emptied, hidden until the world's answer (its window and the cell's index or machine code).
    /// </summary>
    internal (ItemOwner Window, int Code)? Lifting;

    /// <summary>
    /// Shift, Ctrl and Alt (the Highlight key, Alt by default) at the last press (<see cref="LiftCount"/>).
    /// </summary>
    internal bool PressShift, PressCtrl, PressAlt;

    /// <summary>
    /// Meitou's stack splitting (the Advanced page's Split stacks; docs/game/ui-screens.md "Holding an item"): a press lifts the whole stack, half of
    /// it with Shift, one unit with Alt, and Shift + Alt asks how many (<see cref="LiftCount"/>). Not Ctrl: Left Ctrl is a default Orbit binding,
    /// so Ctrl with a mouse move turns the camera.
    /// </summary>
    internal bool SplitStacks;

    /// <summary>
    /// Meitou's open bags (the Advanced page's Open bags at once): a bag shows unless OPEN BAG closed it (<see cref="_bagClosed"/>), not only once
    /// OPEN BAG opened it (<see cref="BagOpen"/>).
    /// </summary>
    internal bool AutoOpenBags;

    /// <summary>
    /// The pinned inventory windows (<see cref="PinnedPrefix"/> and a number) and the character each stays on (docs/game/ui-screens.md section 6).
    /// </summary>
    internal readonly Dictionary<string, CharacterId> PinnedInventories = new(StringComparer.Ordinal);

    /// <summary>
    /// The bag grid dimensions last laid out for each open bag screen, so switching characters or swapping bags re-places a resized bag window.
    /// </summary>
    readonly Dictionary<string, (int Width, int Height)> _bagSize = new(StringComparer.Ordinal);

    /// <summary>
    /// The pinned characters last told to the simulation (<see cref="ShowInventoryCommand"/>), which publishes their grids while they are not
    /// selected.
    /// </summary>
    CharacterId[] _pinnedSent = [];

    /// <summary>
    /// The world and the player's faction <see cref="_pinnedSent"/> was told to. The simulation forgets the pinned characters when the seat moves
    /// to another faction (<see cref="Simulation.Player.PlayerSeat.Rehome"/>) and in a newly loaded world, so they are told again there: a
    /// multiplayer client would keep showing the last grid it got, on which no move or arrange shows.
    /// </summary>
    (long Epoch, int Faction) _pinnedSentTo;

    /// <summary>
    /// The lead at pin time. Meitou tracks subsequent selections too so closing the second window lasts until selection changes.
    /// </summary>
    CharacterId _pinnedFrom = CharacterId.None;

    /// <summary>
    /// The world's count of closings of every inventory window last acted on (<see cref="WorldSnapshot.InventoriesClosed"/>).
    /// </summary>
    long _inventoriesClosed;

    /// <summary>
    /// The bag window's layout as read, registered again for each pinned window's bag.
    /// </summary>
    internal MyGuiLayout? BagLayout;

    /// <summary>
    /// The screen id prefix of the pinned inventory windows.
    /// </summary>
    const string PinnedPrefix = "inventory-pin-";

    /// <summary>
    /// The screen id prefix of the pinned windows' bag windows (the same number as their pinned window's).
    /// </summary>
    const string PinnedBagPrefix = "bag-pin-";

    /// <summary>
    /// Whether <paramref name="screen"/> is a pinned inventory window.
    /// </summary>
    internal static bool IsPinnedInventory(string screen) => screen.StartsWith(PinnedPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="screen"/> is a pinned window's bag window.
    /// </summary>
    internal static bool IsPinnedBag(string screen) => screen.StartsWith(PinnedBagPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="screen"/> is a character window: the inventory, a pinned one, or either's bag. The one way to ask it; never compare
    /// <see cref="ScreenKind"/> with "inventory" or "bag" by hand.
    /// </summary>
    internal static bool IsCharacterWindow(string screen) => ScreenKind(screen) is "inventory" or "bag";

    /// <summary>
    /// The bag window of character window <paramref name="slot"/>.
    /// </summary>
    internal static string BagOf(string slot) => slot == "inventory" ? "bag" : PinnedBagPrefix + slot[PinnedPrefix.Length..];

    /// <summary>
    /// The pinned window a pinned bag window belongs to.
    /// </summary>
    static string PinnedSlotOf(string bag) => PinnedPrefix + bag[PinnedBagPrefix.Length..];

    /// <summary>
    /// The screen a window binds as: a pinned window as the inventory, its bag as the bag, the selected building's own machine window as its kind
    /// (<see cref="ProductionWindows.MachineKind"/>), any other as itself.
    /// </summary>
    internal static string ScreenKind(string screen) =>
        IsPinnedInventory(screen) ? "inventory"
        : IsPinnedBag(screen) ? "bag"
        : ProductionWindows.MachineKind(screen);

    /// <summary>
    /// The screens that show items: the held item goes back when none of them is open.
    /// </summary>
    internal static readonly string[] ItemScreens = ["inventory", "bag", "limbs", "loot", "loot-bag", "trader", .. ProductionWindows.MachineScreens];

    /// <summary>
    /// The character the inventory window (and its bag and limbs) shows: the looter of the open loot or container window while selected, the
    /// customer of a trade the player has selected no one since (<see cref="Meitou.Simulation.Trading.TradeView.HoldsCustomer"/>: the original
    /// opens the talker's window, #1760), else the lead selected character, also while trading (a trade passes to the window's character,
    /// <see cref="Meitou.Simulation.Trading.TradeSystem.TradeWith"/>; a pinned window is its own screen, <see cref="SyncPinnedInventories"/>).
    /// The original always shows the lead selected character, even when another selected one looted (engine choice, issue #389).
    /// </summary>
    internal CharacterSnapshot? InventoryOwner()
    {
        var selected = player.Selected();
        var opener = LootingCharacter();
        if (selected.FirstOrDefault(c => c.Id == opener) is { } looter) return looter;

        var snapshot = player.Session.CurrentSnapshot;
        if (snapshot.Trade is { HoldsCustomer: true } trade && snapshot.Characters.FirstOrDefault(c => c.Id == trade.Customer) is { } customer)
            return customer;

        return selected.FirstOrDefault();
    }

    /// <summary>
    /// The character whose loot or container window is open, none while neither is.
    /// </summary>
    CharacterId LootingCharacter()
    {
        var snapshot = player.Session.CurrentSnapshot;
        return snapshot.OpenLoot.IsNone ? snapshot.ContainerOpener : snapshot.LootOpener;
    }

    /// <summary>
    /// The character a character window shows: a pinned window's (and its bag's), the loot's body, else the inventory owner.
    /// </summary>
    internal CharacterSnapshot? WindowCharacter(string screen)
    {
        if (IsPinnedBag(screen)) screen = PinnedSlotOf(screen);
        return TradeWindows.IsLootScreen(screen) ? player.TradeWindows.LootBody()
            : screen == "limbs" ? LimbsCharacter()
            : PinnedInventories.TryGetValue(screen, out var pinned) ? player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == pinned)
            : IsPinnedInventory(screen) ? null
            : InventoryOwner();
    }

    /// <summary>
    /// The ARRANGE button of a character window (the inventory, a pinned one, a bag, the loot window or its bag) as an enabled action, disabled
    /// unless <paramref name="owner"/> is one of the viewer's own characters: the simulation arranges only those (<c>ArrangeInventory</c>), so the
    /// button is about who owns the inventory, not which window shows it. The one place that rule is bound.
    /// </summary>
    internal void BindArrangeButton(UiBindings b, CharacterSnapshot? owner)
    {
        b.Disabled.Remove("ArrangeButton");
        b.Actions["ArrangeButton"] = "ArrangeButton";
        if (owner is null || !player.IsViewers(owner)) b.Disabled.Add("ArrangeButton");
    }

    /// <summary>
    /// Whether the window belongs to the open loot's body, including its separate limbs window.
    /// </summary>
    internal bool IsLootWindow(string screen) => TradeWindows.IsLootScreen(screen)
        || screen == "limbs" && LimbsCharacter()?.Id == player.Session.CurrentSnapshot.OpenLoot;

    /// <summary>
    /// Whether a bag window shows <paramref name="character"/>'s bag: the inventory's bag, or the bag of their pinned window.
    /// </summary>
    internal bool BagShown(CharacterId character) =>
        player.FaithfulScreens.IsOpen("bag") && InventoryOwner()?.Id == character
        || PinnedInventories.Any(p => p.Value == character && player.FaithfulScreens.IsOpen(BagOf(p.Key)));

    /// <summary>
    /// Shortcut shared by the portrait and inventory pin tooltips.
    /// </summary>
    internal static string PortraitHint => Loc.Tr("Ctrl-click a portrait to open its inventory.");

    /// <summary>
    /// Ctrl-click on a Meitou squad portrait opens or raises one inventory without changing the selection or taking over another window.
    /// </summary>
    internal void OpenPortraitInventory(CharacterSnapshot member)
    {
        if (player.TradeWindows.CharacterInventoryLayout is null) return;

        var screens = player.FaithfulScreens;
        if (PinnedWindowOf(member.Id) is { } existing)
        {
            screens.Open(existing);
            return;
        }

        var lead = InventoryOwner();
        if (lead?.Id == member.Id)
        {
            if (screens.IsOpen("inventory")) screens.Open("inventory");
            else player.ToggleWindow("inventory");

            return;
        }

        string slot = FreePinnedSlot();
        OpenPinned(slot, member.Id);
        _pinnedFrom = lead?.Id ?? CharacterId.None;
        player.InventoryLayout.PlaceCharacterWindow(newCharacter: true, screen: slot);
    }

    /// <summary>
    /// Once a frame: the inventory window's pin (its caption's "O") moves it to a pinned window of its own that stays on its character, and the
    /// inventory opens again beside it for the next character selected, so several inventories show at once (docs/game/ui-screens.md section 6).
    /// Unpinning a pinned window gives it back to the selection when the inventory is closed, else closes it. A pinned window whose character is gone
    /// closes. While a trade or loot window holds the inventory (<see cref="TradeWindows.HoldsInventory"/>) it keeps its place and only its pin shows
    /// pressed. A bag open when the window is pinned stays open as the pinned window's own bag; pinned windows have no limbs window.
    /// </summary>
    internal void SyncPinnedInventories()
    {
        if (player.FaithfulScreens is null || player.TradeWindows.CharacterInventoryLayout is null) return;

        var lead = InventoryOwner();
        if (player.FaithfulScreens.IsPinned("inventory") && lead is not null && !player.TradeWindows.HoldsInventory) PinInventory(lead);

        var snapshot = player.Session.CurrentSnapshot;
        foreach (var (slot, character) in PinnedInventories.ToArray())
        {
            if (!player.FaithfulScreens.IsOpen(slot) || CharacterGone(snapshot, character))
            {
                player.FaithfulScreens.Close(slot);
                PinnedInventories.Remove(slot);
            }
            else if (!player.FaithfulScreens.IsPinned(slot))
            {
                Unpin(slot);
            }
        }

        SyncSelection(lead);

        var shown = PinnedInventories.Values.ToArray();
        var to = (player.Session.Epoch, snapshot.Viewer.Faction);
        if (!shown.SequenceEqual(_pinnedSent) || shown.Length > 0 && to != _pinnedSentTo)
        {
            _pinnedSentTo = to;
            player.Say(new ShowInventoryCommand(_pinnedSent = shown) { Tick = player.Session.CommandTick });
        }
    }

    /// <summary>
    /// Raise an existing pin or open beside it on selection. Faithful keeps reopening the lead window while a different character is pinned.
    /// </summary>
    void SyncSelection(CharacterSnapshot? lead)
    {
        if (PinnedInventories.Count == 0)
        {
            _pinnedFrom = CharacterId.None;
            return;
        }

        if (lead is null) return;

        YieldToPinned(lead);

        if (lead.Id == _pinnedFrom) return;

        if (player.FaithfulScreens.IsOpen("inventory")) player.InventoryLayout.QueueInventoryRow();
        else if (!PinnedInventories.ContainsValue(lead.Id)) OpenBesidePinned();

        if (player.UiMode == UiMode.Meitou) _pinnedFrom = lead.Id;
    }

    /// <summary>
    /// Whether <paramref name="character"/> is absent from both the snapshot's visible characters and the player's squads, so a transient zone
    /// gap in a multiplayer snapshot does not close and unpin a living squad member's inventory window.
    /// </summary>
    static bool CharacterGone(WorldSnapshot snapshot, CharacterId character)
    {
        if (snapshot.Characters.Any(c => c.Id == character)) return false;

        foreach (var squad in snapshot.PlayerSquads)
        {
            if (squad.Members.Contains(character)) return false;
        }

        return true;
    }

    /// <summary>
    /// The pinned window of <paramref name="character"/> (null: none). The original keeps one window per character.
    /// </summary>
    internal string? PinnedWindowOf(CharacterId character) => PinnedInventories.FirstOrDefault(p => p.Value == character).Key;

    /// <summary>
    /// A selection that reaches a character whose pinned window is open: the inventory window (showing the previous lead) closes and the pinned
    /// window comes to the front, not a second window on one character (the original's selection hook finds the window in its per-character
    /// table, raises it and closes the old one: <c>FUN_1406e8ff0</c>, Verified by decompile).
    /// </summary>
    void YieldToPinned(CharacterSnapshot lead)
    {
        if (!player.FaithfulScreens.IsOpen("inventory") || PinnedWindowOf(lead.Id) is not { } slot) return;

        CloseCharacterWindow();
        player.FaithfulScreens.Open(slot);
    }

    /// <summary>
    /// Closes the inventory window with its bag and limbs windows.
    /// </summary>
    internal void CloseCharacterWindow()
    {
        player.FaithfulScreens.Close("inventory");
        player.FaithfulScreens.Close("bag");
        player.FaithfulScreens.Close("limbs");
    }

    /// <summary>
    /// The inventory's pin: the window and its open bag become <paramref name="lead"/>'s pinned window and its bag, where they are.
    /// </summary>
    void PinInventory(CharacterSnapshot lead)
    {
        string slot = PinnedWindowOf(lead.Id) ?? FreePinnedSlot();
        string bag = BagOf(slot);
        bool bagOpen = player.FaithfulScreens.IsOpen("bag") && player.FaithfulScreens.IsRegistered(bag);
        player.FaithfulScreens.SetOffset(slot, player.FaithfulScreens.GetOffset("inventory"));
        if (bagOpen)
        {
            player.FaithfulScreens.SetOffset(bag, player.FaithfulScreens.GetOffset("bag"));
            if (_bagSize.TryGetValue("bag", out var bagSize)) _bagSize[bag] = bagSize;
        }
        player.FaithfulScreens.Close("inventory");
        OpenPinned(slot, lead.Id);
        if (bagOpen) player.FaithfulScreens.Open(bag);

        // The same windows, not new ones: no closing and opening sounds.
        player.InterfaceSounds.SoundScreens.Remove("inventory");
        player.InterfaceSounds.SoundScreens.Add(slot);
        if (bagOpen) MoveSound("bag", bag);
        _pinnedFrom = lead.Id;
    }

    /// <summary>
    /// Binds an independent inventory to its owner and shows its pin pressed.
    /// </summary>
    void OpenPinned(string slot, CharacterId owner)
    {
        PinnedInventories[slot] = owner;
        player.FaithfulScreens.Open(slot);
        player.FaithfulScreens.SetPinned(slot, true);
    }

    /// <summary>
    /// Unpinning: the window (and its open bag) goes back to the inventory where it is when the inventory is closed, else it closes.
    /// </summary>
    void Unpin(string slot)
    {
        PinnedInventories.Remove(slot);
        string bag = BagOf(slot);
        bool hadBagSize = _bagSize.Remove(bag, out var bagSize);

        if (!player.FaithfulScreens.IsOpen("inventory"))
        {
            player.FaithfulScreens.SetOffset("inventory", player.FaithfulScreens.GetOffset(slot));
            player.FaithfulScreens.Open("inventory");
            player.InterfaceSounds.SoundScreens.Add("inventory");
            if (player.FaithfulScreens.IsOpen(bag) && WantsBag(InventoryOwner()))
            {
                player.FaithfulScreens.SetOffset("bag", player.FaithfulScreens.GetOffset(bag));
                if (hadBagSize) _bagSize["bag"] = bagSize;
                player.FaithfulScreens.Open("bag");
                MoveSound(bag, "bag");
            }
        }

        player.InterfaceSounds.SoundScreens.Remove(slot);
        player.FaithfulScreens.Close(slot);
    }

    /// <summary>
    /// Opens the inventory for the character selected after pinning in the next free inventory position.
    /// </summary>
    void OpenBesidePinned()
    {
        player.FaithfulScreens.Open("inventory");
        player.InventoryLayout.PlaceCharacterWindow(newCharacter: true);

        _pinnedFrom = CharacterId.None;
    }

    /// <summary>
    /// A window that goes on as another screen keeps its open sound's state: no closing and opening sounds for it.
    /// </summary>
    void MoveSound(string from, string to)
    {
        if (player.InterfaceSounds.SoundScreens.Remove(from)) player.InterfaceSounds.SoundScreens.Add(to);
    }

    /// <summary>
    /// Closes every inventory window: the character's (bag, limbs, pinned ones), loot and the shown building's. Trade stays (it is the trader's to
    /// end).
    /// </summary>
    internal void CloseInventoryWindows()
    {
        var open = ItemScreens.Where(s => s != "trader")
            .Concat(PinnedInventories.Keys)
            .Where(player.FaithfulScreens.IsOpen)
            .ToList();
        foreach (string screen in open) player.FaithfulScreens.Close(screen);
    }

    /// <summary>
    /// Once an arrangement: closes every inventory window when the world closed them all (a town alarm against the player's; the trade and the open
    /// container close in the world).
    /// </summary>
    internal void SyncClosedInventories()
    {
        long closed = player.Session.CurrentSnapshot.InventoriesClosed;
        if (closed == _inventoriesClosed) return;

        _inventoriesClosed = closed;
        CloseInventoryWindows();
    }

    /// <summary>
    /// Whether any inventory window is open: an item window (<see cref="ItemScreens"/>) or a pinned one.
    /// </summary>
    internal bool AnyInventoryWindowOpen() => ItemScreens.Concat(PinnedInventories.Keys).Any(player.FaithfulScreens.IsOpen);

    /// <summary>
    /// Closes the character's inventory window with its bag and limbs windows, as the inventory key does.
    /// </summary>
    internal void CloseInventory()
    {
        player.FaithfulScreens.Close("inventory");
        player.FaithfulScreens.Close("bag");
        player.FaithfulScreens.Close("limbs");
    }

    /// <summary>
    /// Closes the pinned inventory windows (their bags follow); <see cref="SyncPinnedInventories"/> lets them go.
    /// </summary>
    internal void ClosePinnedInventories()
    {
        foreach (string slot in PinnedInventories.Keys) player.FaithfulScreens.Close(slot);
    }

    /// <summary>
    /// The first pinned window id not in use, registered with the character window's layout the first time.
    /// </summary>
    string FreePinnedSlot()
    {
        int n = 1;
        while (PinnedInventories.ContainsKey(PinnedPrefix + n)) n++;

        string slot = PinnedPrefix + n;
        if (!player.FaithfulScreens.IsRegistered(slot))
            player.FaithfulScreens.Register(slot, player.TradeWindows.CharacterInventoryLayout!);

        string bag = BagOf(slot);
        if (!player.FaithfulScreens.IsRegistered(bag) && BagLayout is not null)
        {
            player.FaithfulScreens.Register(bag, BagLayout);
            player.FaithfulScreens.Follow(bag, slot);
        }

        player.TradeWindows.AnimalWindow.Remove(slot);
        player.FaithfulScreens.Replace(slot, player.TradeWindows.CharacterInventoryLayout!);
        return slot;
    }

    /// <summary>
    /// The item window a screen shows: the inventory owner's, the loot's body, the stock, the shown machine or container; null for other screens.
    /// </summary>
    ItemOwner? WindowOf(string screen) => screen switch
    {
        _ when IsPinnedInventory(screen) || IsPinnedBag(screen) => WindowCharacter(screen) is { } pinned ? ItemOwner.Of(pinned.Id) : null,
        "inventory" or "bag" => InventoryOwner() is { } owner ? ItemOwner.Of(owner.Id) : null,
        "limbs" => LimbsCharacter() is { } limbed ? ItemOwner.Of(limbed.Id) : null,
        "loot" or "loot-bag" => player.TradeWindows.LootBody() is { } body ? ItemOwner.Of(body.Id) : null,
        "trader" => player.Session.CurrentSnapshot.Trade is not null ? ItemOwner.Stock : null,
        _ when ProductionWindows.IsMachineScreen(screen) => player.Production.SiteOf(screen) is { } site ? ItemOwner.AtSite(site) : null,
        _ => null,
    };

    /// <summary>
    /// Whether an item cell (its window and index or machine code) was just lifted whole and waits for the world: it is not drawn.
    /// </summary>
    internal bool Lifted(ItemOwner window, int code) => Lifting is { } l && l.Window == window && l.Code == code;

    /// <summary>
    /// Sends a held-item command with a new serial; the world's published serial says when it was applied.
    /// </summary>
    void SayHeld(HeldCommand command)
    {
        HeldCounter = Math.Max(HeldCounter + 1, Stopwatch.GetTimestamp());
        HeldSerial = HeldCounter;
        HeldSentAt = Stopwatch.GetTimestamp();
        player.Say(command with { Serial = HeldSerial });
    }

    /// <summary>
    /// Puts the held item back where it came from (<see cref="ReturnHeld"/>).
    /// </summary>
    void ReturnHeldItem()
    {
        if (Held is null) return;

        SayHeld(new ReturnHeld { Tick = player.Session.CommandTick });
        Held = null;
    }

    /// <summary>
    /// A press over the windows: places the held item, presses a scroll bar's thumb, or lifts the item under it; false when the windows do not take
    /// it.
    /// </summary>
    internal bool InventoryPointerDown(Vector2 p)
    {
        if (!player.UiVisible || player.FaithfulScreens.HasModal) return false;

        // A press while an item is held places it (the original's MouseInventory press with an item on the mouse).
        if (Held is not null)
        {
            PlaceHeldAt(p);
            return true;
        }

        if (player.FaithfulScreens.HitTest(p) is not { } picked || !picked.Control.Enabled) return false;
        if (player.ScrollBars.ScrollThumbDown(picked.Screen, picked.Control, p)) return true;

        return LiftAt(picked.Screen, picked.Control, p);
    }

    /// <summary>
    /// The button let go: a drag that lifted an item places it; a click leaves it on the mouse.
    /// </summary>
    internal void InventoryPointerUp(Vector2 p)
    {
        player.ScrollBars.ScrollDrag = null;
        if (LiftPress is not { } from) return;

        LiftPress = null;

        // The release places the item it lifted once the pointer has moved (a drag); a click leaves it on the mouse for the next press.
        if (Held is not null && player.UiVisible && Vector2.Distance(from, p) >= PlayerInterface.DragThreshold)
            PlaceHeldAt(p);
    }

    /// <summary>
    /// The Rotate item control at <paramref name="p"/> (docs/game/ui-screens.md "Rotating an item"): turns the held item a quarter, else the grid
    /// item under the pointer in a character's window (one of the player's, or the open loot's body). False when there is nothing to turn there (the control is then free for
    /// what else it is bound to, the camera's orbit by default).
    /// </summary>
    internal bool RotateAt(Vector2 p)
    {
        if (!player.Session.RotateItems || !player.UiVisible || player.FaithfulScreens.HasModal) return false;
        if (Held is { } held) return RotateHeldItem(held);
        if (player.OverPopupOverlay(p)) return false;
        if (player.FaithfulScreens.HitTest(p) is not { } picked || !picked.Control.Enabled) return false;
        if (!picked.Control.Properties.TryGetValue("InventoryItem", out var index)) return false;

        return RotateInPlace(picked.Screen, int.Parse(index, CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Turns the item on the mouse (<see cref="RotateHeld"/>), drawn turned at once; false for a square one.
    /// </summary>
    bool RotateHeldItem(HeldItemView held)
    {
        if (held.Width == held.Height) return false;

        SayHeld(new RotateHeld { Tick = player.Session.CommandTick });
        Held = held.Turned();
        _heldGrab = ClampGrab(_heldGrab, Held);
        return true;
    }

    /// <summary>
    /// Turns grid item <paramref name="code"/> of a character window (the loot's body's too) where it lies (<see cref="RotateItem"/>); false for a
    /// slot's item or a square one.
    /// </summary>
    bool RotateInPlace(string screen, int code)
    {
        if (WindowCharacter(screen) is not { ItemGrid: { } grid } owner) return false;
        if (grid.Items.FirstOrDefault(i => i.Index == code) is not { } item) return false;
        if (!InventoryCommands.IsGridSection(item.Section) || item.Width == item.Height) return false;

        var token = InventoryItemToken.Of(item);
        player.Say(new RotateItem(owner.Id, token) { Tick = player.Session.CommandTick });
        return true;
    }

    /// <summary>
    /// A press on an item cell lifts it (<c>FUN_1407139a0</c>): a character's item, the stock's, a machine's or container's. Nothing for the other
    /// controls. Shift + Alt with stack splitting on asks how many first (<see cref="StackSplitDialog"/>).
    /// </summary>
    bool LiftAt(string screen, UiControl control, Vector2 p)
    {
        Lift? lift = control.Properties.TryGetValue("TradeItem", out var stockIndex) ? StockLift(stockIndex)
            : control.Properties.TryGetValue("MachineItem", out var raw) ? MachineLift(screen, raw)
            : control.Properties.TryGetValue("InventoryItem", out var index) ? InventoryLift(screen, index)
            : control.Properties.TryGetValue(ModWindowSlots.ItemProperty, out var slotItem) ? SlotLift(screen, slotItem)
            : null;
        if (lift is not { } chosen) return false;

        if (SplitStacks && PressShift && PressAlt && chosen.View.Quantity > 1)
        {
            player.StackSplitDialog.Ask(chosen.View, n => LiftUnits(chosen, n, control.Bounds, p, held: false));
            return true;
        }

        LiftUnits(chosen, LiftCount(chosen.View.Quantity), control.Bounds, p, held: true);
        return true;
    }

    /// <summary>
    /// The units a press lifts out of a stack of <paramref name="quantity"/> without the dialog. The original's: one, or the whole stack with Shift
    /// or Ctrl. Meitou's stack splitting (<see cref="SplitStacks"/>): the whole stack, half of it (rounded up) with Shift, one with Alt.
    /// </summary>
    internal int LiftCount(int quantity)
    {
        if (!SplitStacks) return PressShift || PressCtrl ? quantity : 1;
        if (PressShift) return (quantity + 1) / 2;
        return PressAlt ? 1 : quantity;
    }

    /// <summary>
    /// Lifts <paramref name="count"/> units of <paramref name="lift"/> onto the mouse (<see cref="LiftItem"/>), the cell's footprint
    /// <paramref name="cellBounds"/> giving the grab offset. <paramref name="held"/>: the button is still down, so its release may place the item.
    /// </summary>
    void LiftUnits(Lift lift, int count, UiRect cellBounds, Vector2 p, bool held)
    {
        var (code, window, actor, token, view) = lift;
        if (Held is not null) return;

        count = Math.Clamp(count, 1, view.Quantity);
        bool whole = count >= view.Quantity;
        var command = new LiftItem(actor, window, token, count) { Tick = player.Session.CommandTick };
        Hold(command, view with { Quantity = count }, cellBounds, p, held);
        Lifting = whole && !player.Session.EchoedLastInventory ? (window, code) : null;
    }

    /// <summary>
    /// Puts a new item on the mouse as a lift does, its picture <paramref name="view"/> (the debug menu's Items window: <see cref="DebugHoldItem"/>,
    /// from <see cref="ItemOwner.Nowhere"/>); the button is down, so its release after a drag places it. Nothing while an item is held.
    /// </summary>
    internal void HoldNew(DebugHoldItem command, HeldItemView view, UiRect cellBounds, Vector2 p)
    {
        if (Held is not null) return;

        Hold(command, view, cellBounds, p, held: true);
        Lifting = null;
    }

    /// <summary>
    /// Sends <paramref name="command"/>, which puts <paramref name="view"/> on the mouse, and draws it there at once, grabbed where
    /// <paramref name="p"/> is in its cell <paramref name="cellBounds"/>. <paramref name="held"/>: the button is still down.
    /// </summary>
    void Hold(HeldCommand command, HeldItemView view, UiRect cellBounds, Vector2 p, bool held)
    {
        SayHeld(command);
        Held = view;
        var cell = new Vector2(view.Width > 0 ? cellBounds.Width / view.Width : player.InventoryCell,
            view.Height > 0 ? cellBounds.Height / view.Height : player.InventoryCellHeight);
        _heldGrab = ClampGrab((p - new Vector2(cellBounds.X, cellBounds.Y)) / Vector2.Max(cell, Vector2.One), view);
        LiftPress = held ? p : null;
        player.InterfaceSounds.Sound("Item_Lift", item: view.Record);
    }

    /// <summary>
    /// What a press may lift: the cell's code, the window it comes from, the character who takes it, the item, and the whole stack as the mouse
    /// would hold it.
    /// </summary>
    readonly record struct Lift(int Code, ItemOwner Window, CharacterId Actor, InventoryItemToken Token, HeldItemView View);

    /// <summary>
    /// The held view of a whole lifted stack.
    /// </summary>
    static HeldItemView View(string record, string name, string material, int quantity, int width, int height, float? charge, ItemOwner from,
        bool rotated = false) =>
        new(record, name, material, default, "", quantity, width, height, charge, from, -1) { Rotated = rotated };

    /// <summary>
    /// A stock item of the open trade, taken by the customer.
    /// </summary>
    Lift? StockLift(string stockIndex)
    {
        var snapshot = player.Session.CurrentSnapshot;
        int code = int.Parse(stockIndex, CultureInfo.InvariantCulture);
        if (snapshot.Trade is not { } trade || trade.Stock.FirstOrDefault(i => i.Index == code) is not { } stock)
            return null;

        var tip = new InventoryItemView(-1, stock.Record, stock.Name, "", 0, 0, stock.Width, stock.Height, stock.Quantity, stock.Weight,
            stock.Quality)
        {
            Material = stock.Material,
            Rotated = stock.Rotated,
            Company = stock.Company,
            Level = stock.Level,
            Charges = stock.Charges,
            MaxCharges = stock.MaxCharges,
            Unique = stock.Unique,
            BagItems = stock.BagItems,
            Uniform = stock.Uniform,
            Tags = stock.Tags,
        };
        var view = View(stock.Record, stock.Name, stock.Material, stock.Quantity, stock.Width, stock.Height, stock.Charge, ItemOwner.Stock,
            stock.Rotated) with { Tooltip = tip };
        return new(code, ItemOwner.Stock, trade.Customer, stock.Token, view);
    }

    /// <summary>
    /// The sale a right click on <paramref name="control"/> of the machine window <paramref name="screen"/> makes while a trade is open: one unit of
    /// its item, or the whole stack with <paramref name="all"/>, straight to the trader (the original's right click <c>FUN_140714a20</c> takes any
    /// window's item to the partner window). Null for any other control.
    /// </summary>
    internal SellItem? MachineSale(string screen, UiControl control, bool all)
    {
        if (!control.Properties.TryGetValue("MachineItem", out var raw) || MachineLift(screen, raw) is not { } lift) return null;

        return new SellItem(lift.Token, all ? lift.View.Quantity : 1) { Tick = player.Session.CommandTick, Site = lift.Window.Site };
    }

    /// <summary>
    /// An item of the shown machine (its storage, a bench's finished craft, its output or an input), taken by the inventory's or the selected
    /// character.
    /// </summary>
    Lift? MachineLift(string screen, string raw)
    {
        int code = int.Parse(raw, CultureInfo.InvariantCulture);

        if (player.Production.Machine(player.Production.SiteOf(screen)) is not { } m
            || (InventoryOwner() ?? player.Selected().FirstOrDefault()) is not { } who)
        {
            return null;
        }

        var (window, actor) = (ItemOwner.AtSite(m.Site), who.Id);
        int k = code - 10;

        if (code >= 1000 && m.Storage?.Items.FirstOrDefault(i => i.Index == code - 1000) is { } stored)
        {
            var token = new InventoryItemToken(stored.Index, stored.Record, "main", stored.X, stored.Y, stored.Quantity, stored.Quality);
            var view = View(stored.Record, stored.Name, stored.Material, stored.Quantity, stored.Width, stored.Height, stored.Charge, window,
                stored.Rotated) with { Tooltip = stored };
            return new(code, window, actor, token, view);
        }

        if (code == 8 && m.Craft is { Done: [var made, ..] })
        {
            var token = new InventoryItemToken(0, made.Record, "out", 0, 0, made.Quantity, made.Quality);
            return new(code, window, actor, token, View(made.Record, made.Name, made.Material, made.Quantity, made.Width, made.Height, made.Charge,
                window) with { Tooltip = made });
        }

        // A bench section's leftover is its first item (Production.InputSlot.Strays).
        if (code != 8 && k >= 0 && k < m.Inputs.Count && m.Inputs[k].Stray is { } stray)
        {
            var token = new InventoryItemToken(0, stray.Item, $"in{k + 1}", 0, 0, stray.Count, 0);
            return new(code, window, actor, token, View(stray.Item, stray.Name, "", stray.Count, stray.ItemWidth, stray.ItemHeight, null, window));
        }

        if ((code == 8 ? m.Output : k >= 0 && k < m.Inputs.Count ? m.Inputs[k] : null) is { Count: > 0 } slot)
        {
            var token = new InventoryItemToken(0, slot.Item, code == 8 ? "out" : $"in{k + 1}", 0, 0, slot.Count, 0);
            return new(code, window, actor, token, View(slot.Item, slot.Name, "", slot.Count, slot.Width, slot.Height, null, window));
        }

        return null;
    }

    /// <summary>
    /// An item of a mod window's slot (<see cref="ModWindowSlots"/>), taken by the inventory's or the selected character.
    /// </summary>
    Lift? SlotLift(string screen, string code)
    {
        if (player.ModWindowSlots.ItemOf(screen, code) is not var (slot, item) || InventoryOwner() is not { } who)
            return null;

        var window = ItemOwner.AtSite(slot.Slot.Site);
        var view = View(item.Record, item.Name, item.Material, item.Quantity, item.Width, item.Height, item.Charge, window, item.Rotated) with
        {
            Tooltip = item,
        };
        return new(ModWindowSlots.LiftCode(item.Index), window, who.Id, InventoryItemToken.Of(item), view);
    }

    /// <summary>
    /// An item of a character window (a loot window's taken by the looter) that may be moved: a grid, slot or limb item.
    /// </summary>
    Lift? InventoryLift(string screen, string index)
    {
        var snapshot = player.Session.CurrentSnapshot;
        int code = int.Parse(index, CultureInfo.InvariantCulture);
        bool loot = IsLootWindow(screen);

        if (WindowCharacter(screen) is not { ItemGrid: { } grid } owner || grid.Items.FirstOrDefault(i => i.Index == code) is not { } item
            || !(InventoryCommands.IsMovableSection(item.Section) || InventoryCommands.IsLimbSection(item.Section)))
        {
            return null;
        }

        var (window, actor) = (ItemOwner.Of(owner.Id), loot ? snapshot.LootOpener : owner.Id);
        var view = View(item.Record, item.Name, item.Material, item.Quantity, item.Width, item.Height, item.Charge, window, item.Rotated) with
        {
            Tooltip = item,
        };
        return new(code, window, actor, InventoryItemToken.Of(item), view);
    }

    /// <summary>
    /// The grab offset kept at least half a cell inside the item's footprint (<c>FUN_140713560</c>).
    /// </summary>
    static Vector2 ClampGrab(Vector2 grab, HeldItemView item) =>
        new(Math.Clamp(grab.X, 0.5f, MathF.Max(0.5f, item.Width - 0.5f)), Math.Clamp(grab.Y, 0.5f, MathF.Max(0.5f, item.Height - 0.5f)));

    /// <summary>
    /// Where a held item would go.
    /// </summary>
    enum DropKind
    {
        /// <summary>
        /// Nowhere: the world under the pointer.
        /// </summary>
        World,

        /// <summary>
        /// A window, with no section under the pointer.
        /// </summary>
        Window,

        /// <summary>
        /// A window's section, with the snapped cell.
        /// </summary>
        Section,
    }

    /// <summary>
    /// Where the held item would go at a point: nowhere (the world), a window without a section under it, or a window's section with the snapped cell
    /// and its area on screen.
    /// </summary>
    readonly record struct DropSpot(DropKind Kind, ItemOwner Window, string Section, int X, int Y, UiRect Area, UiRect? Clip, bool Shows);

    /// <summary>
    /// The section widgets of an item screen and the sections they are (the trader, storage and bench grids are their window's <c>main</c>); a
    /// character window's include the mods' slots (<see cref="ModSlots"/>).
    /// </summary>
    static (string Widget, string Section)[] SectionsOf(string screen) => ScreenKind(screen) switch
    {
        "inventory" or "loot" =>
        [
            ("backpack_attach", "backpack_attach"), ("back", "back"), ("hip", "hip"), ("shirt", "shirt"), ("head", "head"), ("legs", "legs"),
            ("boots", "boots"), ("armour", "armour"), ("belt", "belt"), .. ModSlots.All.Select(m => (m.Section, m.Section)), ("main", "main"),
        ],
        "bag" or "loot-bag" => [("backpack_content", "backpack_content")],
        "limbs" =>
        [
            ("left_arm_replace", "left_arm_replace"), ("right_arm_replace", "right_arm_replace"), ("left_leg_replace", "left_leg_replace"),
            ("right_leg_replace", "right_leg_replace"),
        ],
        "trader" or "bench" or "storage" => [("backpack_content", "main")],
        "building" => [("in1", "in1"), ("Input1Panel", "in1"), ("in2", "in2"), ("Input2Panel", "in2"), ("out", "out"), ("OutputColumn", "out")],
        _ => [],
    };

    /// <summary>
    /// Where the held item goes when let go at <paramref name="p"/> (<c>FUN_14070e640</c>): the window under the pointer, else under the item's
    /// centre; the section under the pointer (else under the centre); the cell its top-left corner is nearest, moved inside the section
    /// (<c>FUN_14074bec0</c>). <see cref="DropSpot.Shows"/>: the section takes the item and its footprint fits (what is under it does not matter: a
    /// swap is legal), when the placement highlight shows.
    /// </summary>
    DropSpot DropAt(Vector2 p)
    {
        var none = new DropSpot(DropKind.World, default, "", 0, 0, default, null, false);
        if (Held is not { } h) return none;

        var cell = player.InventoryCellSize;
        var topLeft = p - _heldGrab * cell;
        var centre = topLeft + new Vector2(h.Width, h.Height) * cell / 2;
        if ((player.FaithfulScreens.HitTest(p) ?? player.FaithfulScreens.HitTest(centre)) is not { } over) return none;
        if (player.ModWindowSlots.Has(over.Screen)) return SlotSpot(over.Screen, p) ?? none with { Kind = DropKind.Window };
        if (WindowOf(over.Screen) is not { } window) return none with { Kind = DropKind.Window };

        var controls = player.FaithfulScreens.LastFrame.FirstOrDefault(f => f.Id == over.Screen)?.Controls ?? [];

        // A disabled slot (a limb that takes no prosthetic) has no mouse focus in the original: the drop finds no section there.
        foreach (var point in new[] { p, centre })
        {
            foreach (var (name, section) in SectionsOf(over.Screen))
            {
                if (controls.LastOrDefault(c => c.Name == name && c.Bounds.Contains(point.X, point.Y) && (c.Clip?.Contains(point.X, point.Y) ?? true)
                        && c.Properties.GetValueOrDefault("State") != "disabled") is { } slot)
                {
                    // A furnace's in1 grid is its storage, the sim's "main".
                    bool furnaceGrid = name == "in1" && window.Holder == ItemHolder.Site
                        && ProductionWindows.FurnaceSize(player.Production.Machine(window.Site)) is not null;
                    return Spot(window, furnaceGrid ? "main" : section, slot, topLeft, h);
                }
            }
        }

        return none with { Kind = DropKind.Window, Window = window };
    }

    /// <summary>
    /// The wear rules' ask for <paramref name="wearer"/> (null: no wearer) in <paramref name="section"/>, from what the snapshot shows; the item is
    /// filled in by the held item.
    /// </summary>
    static Data.Gameplay.WearAsk WearAskOf(CharacterSnapshot? wearer, string section)
    {
        if (wearer?.Appearance is not { } look) return Data.Gameplay.WearAsk.Of("", "", section: section);

        return Data.Gameplay.WearAsk.Of("", look.Race.StringId, look.Animal is not null, section) with
        {
            CharacterRecord = wearer.RecordId,
            Character = wearer.LastingId.Value,
            Faction = wearer.Faction,
            Player = wearer.IsPlayer,
        };
    }

    /// <summary>
    /// Whether <paramref name="wearer"/>'s race closes <paramref name="section"/> (<c>no hats</c>, <c>no shirts</c>, <c>no shoes</c>). Shown open
    /// while a mod's wear rule can allow items there, it takes only the items a rule allows.
    /// </summary>
    static bool RaceCloses(CharacterSnapshot? wearer, string section) => wearer?.Appearance?.Race is { } race && section switch
    {
        "head" => race.GetBool("no hats"),
        "shirt" => race.GetBool("no shirts"),
        "boots" => race.GetBool("no shoes"),
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="held"/> fits prosthetic section <paramref name="section"/> on <paramref name="wearer"/>: the held item is a
    /// <see cref="Data.Fcs.FcsRecordType.LimbReplacement"/> whose <see cref="Data.Gameplay.Bodies.LimbReplacement.LimbSlotOf"/> matches the section
    /// and whose race rules allow <paramref name="wearer"/>. True for non-limb sections.
    /// </summary>
    internal bool LimbSlotFits(HeldItemView held, CharacterSnapshot? wearer, string section)
    {
        int limbSlot = InventoryCommands.LimbSlotOf(section);
        if (limbSlot < 0) return true;
        if (held.Type != Data.Fcs.FcsRecordType.LimbReplacement) return false;
        if (player.GameDb?.Invoke() is { } db
            && (db.Find(held.Record) is not { } record || Data.Gameplay.Bodies.LimbReplacement.LimbSlotOf(record) != limbSlot))
        {
            return false;
        }

        return held.WearableBy(WearAskOf(wearer, section));
    }

    /// <summary>
    /// The drop in <paramref name="section"/> of <paramref name="window"/> at <paramref name="topLeft"/>: the snapped cell and its area, and whether
    /// the slot takes the item and it fits.
    /// </summary>
    DropSpot Spot(ItemOwner window, string section, UiControl slot, Vector2 topLeft, HeldItemView h)
    {
        var b = slot.Bounds;
        var (columns, rows) = GridOf(window, section);
        var wearer = window.Holder == ItemHolder.Character
            ? player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == window.Character)
            : null;
        var ask = WearAskOf(wearer, section);
        bool takes = InventoryCommands.SlotRefusal(section, h.Type, h.AttachSlot, h.BagItems, h.WearableBy(ask)) is null
            && (!RaceCloses(wearer, section) || Data.Gameplay.RaceLimiter.OpensClosed(ask with { Item = h.Record }))
            && LimbSlotFits(h, wearer, section);

        if (section is "in1" or "in2" or "out")
        {
            takes = section != "out" && player.Production.Machine(window.Site) is { } m
                && int.Parse(section.AsSpan(2), CultureInfo.InvariantCulture) - 1 is var k && k < m.Inputs.Count && m.Inputs[k].Item == h.Record;
        }

        if (columns == 0) return new(DropKind.Section, window, section, 0, 0, b, slot.Clip, takes);

        // Outside the grids the item lies upright, as the placement sets it (a turned 4 x 5 Large Backpack fits the 5 x 4 bag slot).
        if (h.Rotated && !InventoryCommands.IsGridSection(section)) h = h.Turned();

        float cw = InventoryCommands.IsEquipmentSection(section) ? player.InventoryCell : b.Width / columns;
        float ch = InventoryCommands.IsEquipmentSection(section) ? player.InventoryCellHeight : b.Height / rows;
        bool fits = h.Width <= columns && h.Height <= rows;
        int x = Math.Clamp((int)MathF.Round((topLeft.X - b.X) / cw), 0, Math.Max(0, columns - h.Width));
        int y = Math.Clamp((int)MathF.Round((topLeft.Y - b.Y) / ch), 0, Math.Max(0, rows - h.Height));
        return new(DropKind.Section, window, section, x, y, new(b.X + x * cw, b.Y + y * ch, h.Width * cw, h.Height * ch), slot.Clip, takes && fits);
    }

    /// <summary>
    /// The drop in the mod window slot under <paramref name="p"/> (<see cref="ModWindowSlots"/>), which takes the item whole as an equipment
    /// slot; null with no slot there. It shows where the world says the section takes the held item (<see cref="ContainerSectionView.TakesHeld"/>).
    /// </summary>
    DropSpot? SlotSpot(string screen, Vector2 p) =>
        player.ModWindowSlots.SlotAt(screen, p) is { } slot
            ? new(DropKind.Section, ItemOwner.AtSite(slot.Slot.Site), slot.Slot.Section, 0, 0, slot.Bounds, slot.Clip, slot.View.TakesHeld)
            : null;

    /// <summary>
    /// A section's size in cells; 0 x 0 for one that holds one item whatever its footprint (clothing, the bag slot, prosthetics, machine slots).
    /// </summary>
    (int Columns, int Rows) GridOf(ItemOwner window, string section)
    {
        var snapshot = player.Session.CurrentSnapshot;

        switch (window.Holder)
        {
            case ItemHolder.Stock:
                return snapshot.Trade is { } trade ? (trade.StockWidth, trade.StockHeight) : (0, 0);
            case ItemHolder.Site:
                return section == "main" && player.Production.Machine(window.Site)?.StorageSize is { } storage ? storage : (0, 0);
            default:
                if (InventoryCommands.IsSingleSlot(section)) return (0, 0);
                if (InventoryCommands.LiesInCells(section)) return InventoryCommands.SectionSize(section);

                var grid = snapshot.Characters.FirstOrDefault(c => c.Id == window.Character)?.ItemGrid;
                return section == "backpack_content" ? (grid?.BagWidth ?? 0, grid?.BagHeight ?? 0) : (grid?.Width ?? 0, grid?.Height ?? 0);
        }
    }

    /// <summary>
    /// The held item let go (a release after a drag, or a press while holding it): over a window's section it is placed (a sale onto the stock of a
    /// stolen item a shop may catch first asks, as the right click's); over a window elsewhere it goes back; over a squad portrait it is given to
    /// that member, else dropped on the ground, whoever stands or lies under the pointer (<c>FUN_1407136a0</c>).
    /// </summary>
    void PlaceHeldAt(Vector2 p)
    {
        if (Held is not { } h) return;

        player.ArrangeUi();
        var spot = DropAt(p);

        // Let go over a squad portrait, it is given to that member (FUN_1407136a0 asks MainBarGUI::getPortrait); Meitou: the HUD dock's too.
        if (spot.Kind == DropKind.World && player.PortraitBar.PortraitMemberAt(p) is { } member)
        {
            if (h.From == ItemOwner.Of(member)) ReturnHeldItem();
            else
            {
                SayHeld(new GiveHeld(member) { Tick = player.Session.CommandTick });
                Held = null;
            }

            return;
        }

        // Meitou: let go over the debug menu's Items window, it is destroyed.
        if (player.ItemsWindow.Over(p))
        {
            SayHeld(new DebugDestroyHeld { Tick = player.Session.CommandTick });
            Held = null;
            return;
        }

        // Meitou: let go over the multiplayer barter window, it is offered in the trade.
        if (player.Exchange.TryDropHeldAt(p))
        {
            player.InterfaceSounds.Sound("Item_Drop", item: h.Record);
            Held = null;
            return;
        }

        // Meitou: let go over the multiplayer chat panel (uncovered by open windows), it links the item in chat and returns it to its slot.
        if (spot.Kind == DropKind.World && player.Chat.TryDropHeldAt(p, h))
        {
            player.InterfaceSounds.Sound("Item_Drop", item: h.Record);
            ReturnHeldItem();
            return;
        }

        if (spot.Kind == DropKind.World && player.OverHud(p)) spot = spot with { Kind = DropKind.Window };

        switch (spot.Kind)
        {
            case DropKind.Section:
                {
                    var place = new PlaceHeld(spot.Window, spot.Section, spot.X, spot.Y) { Tick = player.Session.CommandTick };
                    bool sale = h.From.Holder != ItemHolder.Stock && spot.Window.Holder == ItemHolder.Stock, exchange = sale
                        || h.From.Holder == ItemHolder.Stock && spot.Window.Holder != ItemHolder.Stock;

                    void Send()
                    {
                        // A bag put on its slot opens its window again (FUN_14070e120).
                        if (spot.Section == "backpack_attach" && spot.Window.Holder == ItemHolder.Character && h.BagItems >= 0)
                            BagOpen.Add(spot.Window.Character);

                        SayHeld(place with { Tick = player.Session.CommandTick });
                        if (!exchange) player.InterfaceSounds.Sound("Item_Drop", item: h.Record);
                        var swapped = player.Session.EchoedHeldItem;
                        Placed = player.Session.Predicts && !player.Session.EchoedLastInventory && spot.Shows && !exchange
                            ? new PlacedItem(h, spot.Area, spot.Clip)
                            : null;
                        Held = swapped;
                        if (Held is { } nextHeld) _heldGrab = ClampGrab(_heldGrab, nextHeld);
                    }

                    if (sale && player.Session.CurrentSnapshot.Trade?.Held is { FenceOdds: { } odds })
                    {
                        player.Confirm("FENCING ITEM", TradeWindows.FenceQuestion(odds), Send);
                        player.UpdateMenuPause();
                        return;
                    }

                    Send();
                    return;
                }
            case DropKind.Window:
                ReturnHeldItem();
                return;
            default:
                // Meitou: an item made on the mouse (the debug menu's Items window) is given to the character under the pointer. Any other falls to
                // the ground, over a character too, with Character_Drop_Ground (FUN_1407136a0): a body never takes it unseen.
                if (h.From.Holder == ItemHolder.Nowhere && player.Picking.PickWhere(p, _ => true) is { } who)
                    SayHeld(new GiveHeld(who) { Tick = player.Session.CommandTick });
                else
                {
                    SayHeld(new DropHeld { Tick = player.Session.CommandTick });
                    player.InterfaceSounds.Sound("Character_Drop_Ground", item: h.Record);
                }

                Held = null;
                return;
        }
    }

    /// <summary>
    /// The held item under the pointer with the placement highlight under it (a half-transparent white rectangle on the snapped cells, shown only
    /// where it may go), and the fencing prompt.
    /// </summary>
    internal void AddInventoryDrag(List<UiControl> controls)
    {
        if (Held is { } h && player.UiVisible)
        {
            if (DropAt(player.Mouse) is { Kind: DropKind.Section, Shows: true } spot)
            {
                controls.Add(new("held-target", "Widget", spot.Area, "", "", "", true, new Dictionary<string, string>(), new Vector4(1, 1, 1, 0.5f),
                    Pickable: false, Clip: spot.Clip));
            }

            float cell = player.InventoryCell;
            var bounds = new UiRect(player.Mouse.X - _heldGrab.X * cell, player.Mouse.Y - _heldGrab.Y * player.InventoryCellHeight,
                h.Width * cell, h.Height * player.InventoryCellHeight);
            player.ItemCells.AddItemCell(controls, "held-item", bounds,
                h.Record, h.Material, h.Name, h.Quantity, null, "HeldItem", 0, null, pickable: false, charge: h.Charge, colour: h.Colour,
                rotated: h.Rotated, tags: h.Tags, playerFaction: IsPlayerItem(h), dyeEnabled: h.DyeEnabled);
        }

        AddPlacedItem(controls);
        player.TradeWindows.AddFencePrompt(controls);
    }

    /// <summary>
    /// The item just placed, on the cells it was put on (<see cref="Placed"/>).
    /// </summary>
    void AddPlacedItem(List<UiControl> controls)
    {
        if (Placed is not { } placed || !player.UiVisible) return;

        var h = placed.View;
        player.ItemCells.AddItemCell(controls, "placed-item", placed.Area, h.Record, h.Material, h.Name, h.Quantity, null, "PlacedItem", 0, placed.Clip,
            pickable: false, charge: h.Charge, colour: h.Colour, rotated: h.Rotated, tags: h.Tags,
            playerFaction: IsPlayerItem(h), dyeEnabled: h.DyeEnabled);
    }

    /// <summary>
    /// Whether <paramref name="item"/> was lifted from a player faction character.
    /// </summary>
    bool IsPlayerItem(HeldItemView item) =>
        item.From.Holder == ItemHolder.Character
        && player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == item.From.Character)?.IsPlayer == true;

    /// <summary>
    /// Right click or Escape: the held item goes back (and a scrollbar drag ends); true when there was one.
    /// </summary>
    internal bool CancelInventoryDrag()
    {
        if (player.FaithfulScreens.HasModal)
            return false;   // the open question (the fencing prompt) takes the key first

        bool captured = Held is not null || player.ScrollBars.ScrollDrag is not null || LiftPress is not null;
        player.ScrollBars.ScrollDrag = null;
        LiftPress = null;
        ReturnHeldItem();
        return captured;
    }

    /// <summary>
    /// The characters whose bag was left open with OPEN BAG: their inventory shows it again when it opens or they are selected.
    /// </summary>
    internal readonly HashSet<CharacterId> BagOpen = [];

    /// <summary>
    /// The characters whose bag was closed with OPEN BAG, which <see cref="AutoOpenBags"/> leaves shut.
    /// </summary>
    readonly HashSet<CharacterId> _bagClosed = [];

    /// <summary>
    /// OPEN BAG, on the inventory window or a pinned one (<paramref name="who"/>, its character): opens or closes the character's bag and
    /// remembers it for them.
    /// </summary>
    internal void ToggleBag(CharacterSnapshot? who = null)
    {
        if ((who ?? InventoryOwner()) is not { } lead) return;
        if (BagWanted(lead.Id))
        {
            BagOpen.Remove(lead.Id);
            _bagClosed.Add(lead.Id);
        }
        else
        {
            BagOpen.Add(lead.Id);
            _bagClosed.Remove(lead.Id);
        }

        if (player.TradeWindows.LootOpenedBag == lead.Id) player.TradeWindows.LootOpenedBag = CharacterId.None;

        SyncBagScreen();
    }

    /// <summary>
    /// The character the limbs window was opened for (it closes when the inventory shows another, as the original's goes with its character's
    /// inventory).
    /// </summary>
    internal CharacterId LimbsOwner = CharacterId.None;

    /// <summary>
    /// Whether the character has the original's limb holder, which enables the LIMBS button (<c>FUN_140645690</c>: made the first time a limb
    /// changes). Meitou: a limb that is not the original now (a stump, a prosthetic or a crushed limb), which no limb ever goes back from.
    /// </summary>
    internal static bool HasLimbWindow(CharacterSnapshot c) => c.LimbBits != 0;

    /// <summary>
    /// The character the limbs window shows: the one it was opened for (the inventory's or the open loot's), else the inventory owner.
    /// </summary>
    CharacterSnapshot? LimbsCharacter() =>
        (!LimbsOwner.IsNone ? player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == LimbsOwner) : null) ?? InventoryOwner();

    /// <summary>
    /// LIMBS (<c>FUN_14070d1e0</c>), on the inventory window or on the open loot's (<paramref name="who"/>, the looted body, as the original's loot
    /// window has the button too): opens the limbs window for that character, or closes it when it is open for them.
    /// </summary>
    internal void ToggleLimbs(CharacterSnapshot? who = null)
    {
        who ??= InventoryOwner();
        bool open = player.FaithfulScreens.IsOpen("limbs");
        if (open) player.FaithfulScreens.Close("limbs");
        if (open && who?.Id == LimbsOwner || who is null || !HasLimbWindow(who)) return;

        LimbsOwner = who.Id;
        player.FaithfulScreens.Open("limbs");
        player.InventoryLayout.PlaceLimbsWindow();
    }

    /// <summary>
    /// Once a frame: the limbs window closes with the window of the character it shows (the inventory, or the open loot), or when that window shows
    /// another character.
    /// </summary>
    internal void SyncLimbsScreen()
    {
        if (!player.FaithfulScreens.IsOpen("limbs")) return;

        bool shown = player.FaithfulScreens.IsOpen("inventory") && InventoryOwner()?.Id == LimbsOwner
            || player.FaithfulScreens.IsOpen("loot") && player.TradeWindows.LootBody()?.Id == LimbsOwner;
        if (!shown) player.FaithfulScreens.Close("limbs");
    }

    /// <summary>
    /// Once a frame: the inventory's and the pinned windows' bag windows (<see cref="SyncInventoryBag"/>, <see cref="SyncPinnedBag"/>).
    /// </summary>
    void SyncBagScreen()
    {
        SyncInventoryBag();
        foreach (string slot in PinnedInventories.Keys) SyncPinnedBag(slot);

        player.InventoryLayout.PlacePendingInventories();
    }

    /// <summary>
    /// Whether a character window shows <paramref name="shown"/>'s bag: they wear one and want it open (<see cref="BagWanted"/>).
    /// </summary>
    bool WantsBag(CharacterSnapshot? shown) => shown is { ItemGrid: { BagWidth: > 0, BagHeight: > 0 } } && BagWanted(shown.Id);

    /// <summary>
    /// Whether the character's bag is wanted open: left open with OPEN BAG, or with <see cref="AutoOpenBags"/> not closed with it.
    /// </summary>
    bool BagWanted(CharacterId id) => BagOpen.Contains(id) || AutoOpenBags && !_bagClosed.Contains(id);

    /// <summary>
    /// Records <paramref name="owner"/>'s current bag grid size for <paramref name="screen"/> and returns whether it changed from the last laid-out
    /// size (clears the record when <paramref name="owner"/> is null or has no bag).
    /// </summary>
    internal bool NoteBagSize(string screen, CharacterSnapshot? owner)
    {
        if (owner?.ItemGrid is not { BagWidth: > 0, BagHeight: > 0 } grid)
        {
            _bagSize.Remove(screen);
            return false;
        }

        var size = (grid.BagWidth, grid.BagHeight);
        bool resized = _bagSize.TryGetValue(screen, out var previous) && previous != size;
        _bagSize[screen] = size;
        return resized;
    }

    /// <summary>
    /// A pinned window's bag window is open while the window is and its character wants it (<see cref="WantsBag"/>), beside it on its left.
    /// </summary>
    void SyncPinnedBag(string slot)
    {
        string bag = BagOf(slot);
        if (!player.FaithfulScreens.IsRegistered(bag)) return;

        var owner = WindowCharacter(slot);
        bool want = player.FaithfulScreens.IsOpen(slot) && WantsBag(owner);
        bool open = player.FaithfulScreens.IsOpen(bag);
        if (!want)
        {
            NoteBagSize(bag, null);
            if (!open) return;

            player.FaithfulScreens.Close(bag);
            player.InventoryLayout.QueueInventoryRow();
            return;
        }

        if (!NoteBagSize(bag, owner) && open) return;

        if (!open) player.FaithfulScreens.Open(bag);
        if (!player.InventoryLayout.QueueInventoryRow())
            player.InventoryLayout.PlaceInventoryBeside(bag, left: true, anchor: slot);
    }

    /// <summary>
    /// The bag window is open while the inventory is and the lead character wants it (<see cref="WantsBag"/>).
    /// </summary>
    void SyncInventoryBag()
    {
        var owner = InventoryOwner();
        bool want = player.FaithfulScreens.IsOpen("inventory") && WantsBag(owner);
        bool open = player.FaithfulScreens.IsOpen("bag");
        if (!want)
        {
            NoteBagSize("bag", null);
            if (!open) return;

            player.FaithfulScreens.Close("bag");
            player.InventoryLayout.QueueInventoryRow();

            if (player.TradeWindows.ShownTrader.IsNone && player.FaithfulScreens.IsOpen("loot"))
                player.InventoryLayout.PlaceWindowRow();

            return;
        }

        if (!NoteBagSize("bag", owner) && open) return;

        if (!open) player.FaithfulScreens.Open("bag");
        if (player.InventoryLayout.QueueInventoryRow()) return;

        if (player.TradeWindows.ShownTrader.IsNone)
            player.InventoryLayout.PlaceBagWindow();
        else
            player.TradeWindows.PlaceTradeWindows();
    }

    /// <summary>
    /// Once a frame: the held item is the world's again once its last command was applied (or after <see cref="ClientSession.HeldWaitSeconds"/>), and goes back
    /// when the window it came from is closed, whatever other item windows stay open (<c>FUN_1406e53d0</c>: removing the held item's source window
    /// returns it).
    /// </summary>
    internal void ValidateInventoryDrag()
    {
        SyncBagScreen();
        var snapshot = player.Session.CurrentSnapshot;
        if (HeldSerial != 0 && snapshot.HeldSerial != HeldSerial && Stopwatch.GetElapsedTime(HeldSentAt).TotalSeconds < player.Session.HeldWaitSeconds)
            return;

        HeldSerial = 0;
        (Lifting, Placed) = (null, null);
        var was = Held;
        Held = snapshot.Held;
        if (Held is { } h && (was is null || was.Width != h.Width || was.Height != h.Height))
            _heldGrab = ClampGrab(_heldGrab, h);
        if (Held is { } held && !player.FaithfulScreens.HasModal && !SourceWindowOpen(held.From)) ReturnHeldItem();
    }

    /// <summary>
    /// Whether an open item window, pinned inventory or mod window's slot shows <paramref name="from"/>, the window the held item came from; for
    /// an item made on the mouse (<see cref="ItemOwner.Nowhere"/>), whether the debug menu's Items window that made it is open (closed, the item
    /// is deleted).
    /// </summary>
    bool SourceWindowOpen(ItemOwner from)
    {
        if (from.Holder == ItemHolder.Nowhere) return player.ItemsWindow.Shown;

        return player.ModWindowSlots.Shows(from)
            || ItemScreens.Concat(PinnedInventories.Keys)
                .Where(player.FaithfulScreens.IsOpen)
                .Any(screen => WindowOf(screen) == from);
    }
}
