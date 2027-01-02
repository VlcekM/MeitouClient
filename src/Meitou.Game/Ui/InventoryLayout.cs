using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Characters;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Meitou.Game.Ui;

/// <summary>
/// The inventory windows' geometry: where they open beside each other, their grids and the data panel's summary lines.
/// </summary>
sealed class InventoryLayout(PlayerInterface player)
{
    #region Window placement

    /// <summary>
    /// The main inventory has an opening position to retain when closed and reopened.
    /// </summary>
    bool _inventoryPlaced;

    /// <summary>
    /// A Meitou inventory row awaiting its bag sizes. An empty string repacks the existing windows in place.
    /// </summary>
    string? _pendingRow;

    /// <summary>
    /// A window's geometry at the inventory scale: a bag window sized to its bag, the trader's own.
    /// </summary>
    internal void BindInventoryGeometry(string id, UiBindings b)
    {
        b.TemplateScale = player.UiScale;
        b.WindowPosition = new Vector2(InventoryPlacement.Margin(player.Width, player.Height));
        if (InventoryWindows.ScreenKind(id) is "bag" or "loot-bag")
        {
            var owner = player.InventoryWindows.WindowCharacter(id);
            if (owner?.ItemGrid is { } bag)
            {
                BindContainerGeometry(id, b, bag.BagWidth, bag.BagHeight, fixedTop: true);
            }
        }

        if (InventoryWindows.ScreenKind(id) is "inventory" or "loot"
            && player.InventoryWindows.WindowCharacter(id) is { ItemGrid: { } grid } character)
        {
            BindCharacterGeometry(id, b, grid, TradeWindows.IsAnimal(character), LeavesMainOut(character));
        }

        if (id == "trader") player.TradeWindows.BindTraderGeometry(b);
    }

    /// <summary>
    /// Keeps room for the height-scaled equipment cells when a narrow viewport compresses the layout's horizontal fractions, and grows animal
    /// windows whose open <c>main</c> grid exceeds the stock slot (e.g. Cleanser Unit's 18 x 18 grid).
    /// </summary>
    void BindCharacterGeometry(string id, UiBindings bindings, InventoryView grid, bool animal, bool mainClosed)
    {
        // The stock human and animal layouts expect different widths for their equipment columns at the same cell size.
        int layoutWidth = WidthAtReferenceAspect(animal ? 1920 : 2048);
        var geometry = new InventoryGeometry(player.FaithfulScreens.Layout(id), layoutWidth, player.Height, player.InterfaceScale, player.UiScale);
        var mainSize = new System.Numerics.Vector2(grid.Width * player.InventoryCell, grid.Height * player.InventoryCellHeight);
        if (!animal) geometry.FitCharacter(mainSize);
        else if (!mainClosed) geometry.FitAnimal(mainSize);

        geometry.Bind(bindings);
    }

    /// <summary>
    /// Keeps real-position widgets at least as wide relative to the viewport height as the stock layout expects.
    /// </summary>
    int WidthAtReferenceAspect(int referenceWidth) => Math.Max(player.Width, (int)MathF.Ceiling(referenceWidth * player.Height / 1080f));

    /// <summary>
    /// Places the bag window: in the window row while a loot or linked container window is open (<see cref="InWindowRow"/>), else beside the
    /// inventory on its left.
    /// </summary>
    internal void PlaceBagWindow()
    {
        if (InWindowRow())
            PlaceWindowRow();
        else
            PlaceInventoryBeside("bag", left: true);
    }

    /// <summary>
    /// Whether the inventory's windows are laid out as one row (<see cref="PlaceWindowRow"/>): a loot window, or a machine or container window
    /// linked beside the inventory, is open.
    /// </summary>
    internal bool InWindowRow() => player.FaithfulScreens.IsOpen("loot") || player.Production.LinkedScreen() is not null;

    /// <summary>
    /// The open windows' bounds by screen, as laid out now.
    /// </summary>
    Dictionary<string, UiRect> WindowRoots()
    {
        var roots = new Dictionary<string, UiRect>(StringComparer.Ordinal);
        var frames = player.FaithfulScreens.Arrange(player.Width, player.Height, player.ScreenRouter.BindFaithfulScreen,
            player.ScreenRouter.AddFaithfulContent);
        foreach (var f in frames)
        {
            if (f.Controls.FirstOrDefault(c => c.Type == "Window") is { } window) roots[f.Id] = window.Bounds;
        }

        return roots;
    }

    /// <summary>
    /// Clear saved placements and lay out open groups with the same rules as on first opening.
    /// </summary>
    internal void ResetPositions()
    {
        var screens = player.FaithfulScreens;
        screens.ResetPositions();
        if (screens.IsOpen("trader")) player.TradeWindows.PlaceTradeWindows();
        else if (!QueueInventoryRow()) PlaceWindowRow(opening: true);
        foreach (string id in ProductionWindows.MachineScreens)
            if (screens.IsOpen(id) && player.Production.LinkedScreen() != id) PlaceMachineWindow(id);
    }

    /// <summary>
    /// Places a newly opened independent character inventory after the other inventory windows, using another row when necessary. One that keeps its
    /// place comes back onto the screen if it was left off it.
    /// </summary>
    internal void PlaceCharacterWindow(bool newCharacter = false, string screen = "inventory")
    {
        if (QueueInventoryRow(screen)) return;
        if (_inventoryPlaced && !newCharacter)
        {
            BringOntoScreen(screen);
            return;
        }

        var roots = WindowRoots();
        if (!roots.TryGetValue(screen, out var own)) return;

        if (screen == "inventory") _inventoryPlaced = true;

        var occupied = roots
            .Where(p => p.Key != screen && InventoryWindows.IsCharacterWindow(p.Key))
            .Select(p => p.Value)
            .ToArray();
        var position = InventoryPlacement.FindSpace(player.Width, player.Height, own.Width, occupied);
        foreach (string machine in ProductionWindows.MachineScreens)
        {
            if (roots.TryGetValue(machine, out var r)) position.X = Math.Max(position.X, r.X + r.Width);
        }

        // Beside a wide machine window there may be no room left: it overlaps that window rather than leave the screen.
        MoveWindow(screen, own, OnScreen(own, position));
    }

    /// <summary>
    /// Moves <paramref name="screen"/>'s window back inside the screen when a part of it is outside (<b>Engine</b>: its caption, which drags it, could
    /// be out of reach).
    /// </summary>
    void BringOntoScreen(string screen)
    {
        if (!WindowRoots().TryGetValue(screen, out var own)) return;

        var at = new Vector2(own.X, own.Y);
        var inside = OnScreen(own, at);
        if (inside != at) MoveWindow(screen, own, inside);
    }

    /// <summary>
    /// <paramref name="position"/> moved so <paramref name="window"/> lies inside the screen; one larger than the screen keeps its top left on it.
    /// </summary>
    Vector2 OnScreen(UiRect window, Vector2 position) =>
        new(Math.Clamp(position.X, 0, Math.Max(0, player.Width - window.Width)), Math.Clamp(position.Y, 0, Math.Max(0, player.Height - window.Height)));

    /// <summary>
    /// Wait until both the main and pinned bags have synced before measuring independent Meitou inventories. Linked screens keep their own layout.
    /// </summary>
    internal bool QueueInventoryRow(string? opening = null)
    {
        if (player.UiMode != UiMode.Meitou || InWindowRow() || !player.TradeWindows.ShownTrader.IsNone) return false;

        int count = player.InventoryWindows.PinnedInventories.Count;
        if (player.FaithfulScreens.IsOpen("inventory")) count++;
        if (count < 2) return false;

        _pendingRow = opening ?? _pendingRow ?? "";
        return true;
    }

    /// <summary>
    /// Append the newly opened character to the existing windows in screen order. Each open backpack travels immediately before its inventory.
    /// </summary>
    internal void PlacePendingInventories()
    {
        if (_pendingRow is not { } opening) return;

        _pendingRow = null;
        var roots = WindowRoots();
        var row = roots.Keys
            .Where(id => InventoryWindows.ScreenKind(id) == "inventory")
            .OrderBy(id => id == opening)
            .ThenBy(id => roots[id].Y)
            .ThenBy(id => roots[id].X)
            .ToArray();
        if (row.Length < 2) return;

        if (roots.ContainsKey("inventory")) _inventoryPlaced = true;
        PlaceInventoryGroups(row, roots);
    }

    /// <summary>
    /// Keep the first group's position where possible, sliding left to fit the row before wrapping whole groups.
    /// </summary>
    void PlaceInventoryGroups(string[] row, Dictionary<string, UiRect> roots)
    {
        float Width(string id) => roots[id].Width + roots.GetValueOrDefault(InventoryWindows.BagOf(id)).Width;
        var first = roots[row[0]];
        float total = row.Sum(Width);
        float start = first.X + first.Width - Width(row[0]);
        var position = new Vector2(Math.Clamp(start, 0, Math.Max(0, player.Width - total)), first.Y);
        var occupied = new List<UiRect>();

        foreach (string id in row)
        {
            float width = Width(id);
            if (total > player.Width) position = InventoryPlacement.FindSpace(player.Width, player.Height, width, occupied);

            occupied.Add(new(position.X, position.Y, width, roots[id].Height));

            string bag = InventoryWindows.BagOf(id);
            if (roots.TryGetValue(bag, out var backpack))
            {
                MoveWindow(bag, backpack, position);
                position.X += backpack.Width;
            }

            MoveWindow(id, roots[id], position);
            position.X += roots[id].Width;
        }
    }

    /// <summary>
    /// Moves a window from its measured bounds to a screen position, retaining the layout's own origin.
    /// </summary>
    void MoveWindow(string screen, UiRect bounds, Vector2 position)
    {
        var offset = player.FaithfulScreens.GetOffset(screen) + position - new Vector2(bounds.X, bounds.Y);
        player.FaithfulScreens.SetOffset(screen, offset);
    }

    /// <summary>
    /// Places the linked windows edge to edge (<c>FUN_1406e4960</c>, <b>Verified</b>: each character's bag before it, the linked target at its
    /// partner's right edge and top, nothing held on the screen): limbs, own bag, own inventory, the linked machine or container, looted bag, looted
    /// character. <paramref name="opening"/>, an order opening the pair: from the opening margin with its top at the margin, where the original's
    /// looter window opens once the order has closed every inventory window (<c>FUN_1407918a0</c>, <b>Verified</b>); otherwise from the inventory
    /// where it is, at the margin at the least, and further left when the row would leave the screen (<b>Engine</b>).
    /// </summary>
    internal void PlaceWindowRow(bool opening = false)
    {
        var roots = WindowRoots();
        string linked = player.Production.LinkedScreen() ?? "";
        var row = new[] { "limbs", "bag", "inventory", linked, "loot-bag", "loot" }.Where(roots.ContainsKey).ToArray();
        float margin = InventoryPlacement.Margin(player.Width, player.Height);
        float before = row.TakeWhile(s => s != "inventory").Sum(s => roots[s].Width);
        var own = roots.GetValueOrDefault("inventory", new(margin, margin, 0, 0));
        if (opening) own = own with { X = margin + before, Y = margin };

        float x = own.X - before, y = own.Y;
        if (!opening) x = Math.Min(x, player.Width - row.Sum(s => roots[s].Width));
        x = Math.Max(margin, x);
        foreach (string screen in row)
        {
            var r = roots[screen];
            MoveWindow(screen, r, new(x, screen == "limbs" ? margin : y));
            x += r.Width;
        }
    }

    /// <summary>
    /// The limbs window's place (<c>FUN_1406e4960</c>, <b>Verified</b>): its right edge on the left edge of the inventory (of its bag window when
    /// that is open), its top at the margin (5% of the smaller screen side); when that is off the screen, at the left edge with the inventory and its
    /// bag pushed right of it. Not moved with the inventory afterwards. With a loot or linked container window open it joins the window row instead.
    /// </summary>
    internal void PlaceLimbsWindow()
    {
        if (InWindowRow())
        {
            PlaceWindowRow();
            return;
        }

        var roots = WindowRoots();
        UiRect? Root(string screen) => roots.TryGetValue(screen, out var r) ? r : null;
        if (Root("limbs") is not { } limbs || (Root("bag") ?? Root("inventory")) is not { } anchor) return;

        float margin = 0.05f * Math.Min(player.Width, player.Height);
        float x = anchor.X - limbs.Width;
        if (x < 0)
        {
            foreach (string screen in new[] { "inventory", "bag" })
            {
                if (player.FaithfulScreens.IsOpen(screen))
                    player.FaithfulScreens.SetOffset(screen, player.FaithfulScreens.GetOffset(screen) + new Vector2(-x, 0));
            }

            x = 0;
        }

        player.FaithfulScreens.SetOffset("limbs", player.FaithfulScreens.GetOffset("limbs") + new Vector2(x - limbs.X, margin - limbs.Y));
    }

    /// <summary>
    /// A selected building's own window's place (<c>FUN_1406e6640</c>, <b>Verified</b>): its bottom-left corner on the HUD's anchor above the
    /// information panel (<see cref="PlayerInterface.OwnWindowAnchor"/>, above it extended with the Meitou fix); nothing else moves. Linked beside
    /// the looter's inventory, a window is placed in the window row instead (<see cref="PlaceWindowRow"/>).
    /// </summary>
    internal void PlaceMachineWindow(string id)
    {
        var roots = WindowRoots();
        if (!roots.TryGetValue(id, out var window) || player.OwnWindowAnchor() is not { } anchor) return;

        MoveToAnchor(id, window, anchor);
    }

    /// <summary>
    /// Meitou fix (<see cref="PlayerInterface.FixBuildingWindowClear"/>): after the information panel's ^ button, moves each open building window
    /// whose bottom-left corner is still on the anchor it had before (<paramref name="from"/>) onto the new one; a window the player dragged away
    /// or one linked beside the looter's inventory stays.
    /// </summary>
    internal void FollowOwnWindowAnchor(Vector2 from)
    {
        if (player.OwnWindowAnchor() is not { } anchor || anchor == from) return;

        var roots = WindowRoots();
        string? linked = player.Production.LinkedScreen();
        foreach (string id in ProductionWindows.MachineScreens)
        {
            if (id == linked || !roots.TryGetValue(id, out var window)) continue;

            var corner = new Vector2(window.X, window.Y + window.Height);
            if (Vector2.Distance(corner, from) < 1) MoveToAnchor(id, window, anchor);
        }
    }

    /// <summary>
    /// Puts window <paramref name="id"/>'s bottom-left corner on <paramref name="anchor"/>; with the fix, a window taller than the room above the
    /// anchor keeps its top on the screen.
    /// </summary>
    void MoveToAnchor(string id, UiRect window, Vector2 anchor)
    {
        float top = anchor.Y - window.Height;
        if (player.FixBuildingWindowClear) top = Math.Max(0, top);

        var move = new Vector2(anchor.X - window.X, top - window.Y);
        player.FaithfulScreens.SetOffset(id, player.FaithfulScreens.GetOffset(id) + move);
    }

    /// <summary>
    /// Puts window <paramref name="id"/> beside <paramref name="anchor"/>'s, moving the anchor in when the pair would not fit the screen.
    /// </summary>
    internal void PlaceInventoryBeside(string id, bool left, string anchor = "inventory")
    {
        var roots = WindowRoots();
        if (!roots.TryGetValue(id, out var other) || !roots.TryGetValue(anchor, out var own)) return;

        float x = left ? own.X - other.Width : own.X + own.Width;

        // A bag placed on the left must stay at the opening margin and right of an open machine or container window on the anchor's left (the
        // original opens the bag, then the character, from there); a linked window on the right only has to stay on the screen.
        float floor = 0;
        if (left)
        {
            floor = InventoryPlacement.Margin(player.Width, player.Height);
            foreach (string machine in ProductionWindows.MachineScreens)
            {
                if (roots.TryGetValue(machine, out var r) && machine != id && r.X < own.X) floor = Math.Max(floor, r.X + r.Width);
            }
        }

        // Make room for the pair without changing either frame's size.
        if (x < floor || x + other.Width > player.Width)
        {
            float ownX = left
                ? Math.Min(player.Width - own.Width, floor + other.Width)
                : Math.Max(0, player.Width - other.Width - own.Width);
            player.FaithfulScreens.SetOffset(anchor, player.FaithfulScreens.GetOffset(anchor) + new Vector2(ownX - own.X, 0));
            x = left ? ownX - other.Width : ownX + own.Width;
        }

        player.FaithfulScreens.SetOffset(id, player.FaithfulScreens.GetOffset(id) + new Vector2(x - other.X, own.Y - other.Y));
    }

    #endregion

    #region Equipment

    /// <summary>
    /// The four prosthetic slots (<c>FUN_1400d04d0</c>, <c>FUN_1401534f0</c>, <b>Verified</b>): arms 2 x 6 cells, legs 2 x 7; a slot is enabled only
    /// for a stump or a fitted prosthetic, else drawn with the skin's disabled tile and refusing drops (the simulation's check).
    /// </summary>
    internal void ArrangeLimbSlots(List<UiControl> controls, CharacterSnapshot lead)
    {
        for (int k = 0; k < 4; k++)
        {
            string section = k switch { 0 => "left_arm_replace", 1 => "right_arm_replace", 2 => "left_leg_replace", _ => "right_leg_replace" };
            int index = controls.FindIndex(c => c.Name == section);
            if (index < 0) continue;

            var slot = controls[index];
            int state = (lead.LimbBits >> (2 * k)) & 3;
            bool open = state is (int)Simulation.Bodies.LimbState.Stump or (int)Simulation.Bodies.LimbState.Replaced;
            controls[index] = slot with
            {
                Bounds = slot.Bounds with { Width = 2 * player.InventoryCell, Height = (k < 2 ? 6 : 7) * player.InventoryCellHeight },
                Properties = new Dictionary<string, string>(slot.Properties)
                {
                    ["TileSize"] = FormattableString.Invariant($"{player.InventoryCell} {player.InventoryCellHeight}"),
                    ["State"] = open ? "normal" : "disabled",
                },
            };
        }
    }

    /// <summary>
    /// The equipment slots disabled for the character (<see cref="CharacterSnapshot.ClosedSlots"/>): the skin's disabled (red) tile, and drops find
    /// no section there.
    /// </summary>
    internal static void CloseSlots(List<UiControl> controls, CharacterSnapshot lead)
    {
        foreach (string section in lead.ClosedSlots)
        {
            int index = controls.FindIndex(c => c.Name == section);
            if (index < 0) continue;

            var closed = new Dictionary<string, string>(controls[index].Properties) { ["State"] = "disabled" };
            controls[index] = controls[index] with { Properties = closed };
        }
    }

    /// <summary>
    /// Control name prefixes and property keys for per-character equipment slot visibility toggles.
    /// </summary>
    internal const string DyeAction = "slot-dye:", HeadHairAction = "head-hair:", SlotTogglePrefix = "slot-vis-",
        SlotVeilPrefix = "slot-hidden-veil-", SlotToggleActionPrefix = "slot-vis:", SlotHiddenProp = "SlotHidden";

    /// <summary>
    /// Adds a small corner visibility toggle button (and a subtle dimming veil when hidden) to every enabled, hideable worn equipment slot of
    /// <paramref name="lead"/> (vanilla armour/clothing/belt/backpack plus any mod-added <see cref="ModSlots"/>, and in the limbs window each open
    /// prosthetic slot). Shown only on the viewer's own character inventory and limbs windows, never on looted NPCs or other player factions'
    /// characters.
    /// </summary>
    internal void AddSlotVisibilityToggles(List<UiControl> controls, CharacterSnapshot lead)
    {
        float scale = player.UiScale;
        float pad = MathF.Round(2f * scale);
        int count = controls.Count;

        for (int i = 0; i < count; i++)
        {
            var slot = controls[i];
            if (!InventoryCommands.IsHideableSlot(slot.Name)) continue;
            if (string.Equals(slot.Properties.GetValueOrDefault("State"), "disabled", StringComparison.OrdinalIgnoreCase)) continue;
            if (slot.Bounds.Width < 12f || slot.Bounds.Height < 12f) continue;

            bool hidden = lead.HiddenSlots.Contains(slot.Name);
            if (hidden) AddSlotVeil(controls, slot);

            float size = MathF.Round(MathF.Min(Math.Clamp(16f * scale, 14f, 22f), MathF.Min(slot.Bounds.Width, slot.Bounds.Height) * 0.55f));
            var btnRect = new UiRect(
                MathF.Round(slot.Bounds.X + slot.Bounds.Width - size - pad),
                MathF.Round(slot.Bounds.Y + pad),
                size,
                size);
            AddEyeToggle(controls, slot, btnRect, hidden);
            if (slot.Name == "head" && !hidden) AddHeadHairToggle(controls, lead, slot, btnRect, pad);
            AddDyeToggle(controls, lead, slot, btnRect, pad);
        }
    }

    /// <summary>
    /// Dims the slot below both controls when its gear is hidden.
    /// </summary>
    static void AddSlotVeil(List<UiControl> controls, UiControl slot)
    {
        var clip = slot.Clip is { } c ? slot.Bounds.Intersect(c) : slot.Bounds;
        controls.Add(new UiControl(
            SlotVeilPrefix + slot.Name,
            "Widget",
            slot.Bounds,
            "",
            "",
            "",
            false,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["NeedMouse"] = "false" },
            new Vector4(0.05f, 0.04f, 0.04f, 0.48f),
            Clip: clip));
    }

    /// <summary>
    /// Adds the visibility toggle with the current server visibility rules.
    /// </summary>
    void AddEyeToggle(List<UiControl> controls, UiControl slot, UiRect btnRect, bool hidden)
    {
        string tip = hidden ? Loc.Tr("Show slot") : Loc.Tr("Hide slot");
        var props = VisibilityToggleProps(tip, hidden);

        controls.Add(new UiControl(
            SlotTogglePrefix + slot.Name,
            "Button",
            btnRect,
            hidden ? "X" : "o",
            SlotToggleActionPrefix + slot.Name,
            "Kenshi_Button1Skin",
            true,
            props,
            default,
            Clip: slot.Clip));
    }

    /// <summary>
    /// Places the head-slot hair toggle beside the slot eye (or below it if the slot is too narrow) when headgear is equipped on a character with
    /// hair.
    /// </summary>
    void AddHeadHairToggle(List<UiControl> controls, CharacterSnapshot lead, UiControl slot, UiRect eye, float pad)
    {
        if (lead.ItemGrid?.Items.Any(i => i.Section == "head") != true) return;
        if (lead.DrawnLook() is not { Animal: null, Headless: false, HidesHead: false } look) return;
        if (look.Hair is null && look.HiddenHair is null) return;

        bool shown = HairFit.ShowsHair(look, lead.HeadgearHair);
        float leftX = eye.X - eye.Width - pad;
        var bounds = leftX >= slot.Bounds.X + pad
            ? eye with { X = leftX }
            : eye with { Y = eye.Y + eye.Height + pad };
        string tip = shown ? Loc.Tr("Hide hair") : Loc.Tr("Show hair");
        var props = VisibilityToggleProps(tip, !shown);

        controls.Add(new UiControl(
            SlotTogglePrefix + "hair-" + slot.Name,
            "Button",
            bounds,
            shown ? "H" : "-",
            HeadHairAction + slot.Name,
            "Kenshi_Button1Skin",
            true,
            props,
            default,
            Clip: slot.Clip));
    }

    /// <summary>
    /// Builds standard toggle button properties and applies server visibility warnings when hidden-slot overrides are local or PvP-scoped.
    /// </summary>
    Dictionary<string, string> VisibilityToggleProps(string tip, bool selected)
    {
        var rules = player.Session.CurrentSnapshot.Rules;
        var props = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NeedMouse"] = "true",
            ["StateSelected"] = selected ? "true" : "false",
            [SlotHiddenProp] = selected ? "true" : "false",
            ["TextAlign"] = "Center",
        };

        if (rules.LocalHiddenSlots || rules.PvpHiddenSlots)
        {
            props[UiTooltips.Type] = "1";
            props[UiTooltips.Size] = "2";
            props[UiTooltips.KeyPrefix + "0"] = tip;
            string warning = rules.PvpHiddenSlots
                ? Loc.Tr("Hostile factions see this gear. In PvP zones all other factions see it.")
                : Loc.Tr("Only applies to your own view; other players still see it.");
            props[UiTooltips.KeyPrefix + "1"] = "#777777" + warning;
        }
        else
        {
            props[UiTooltips.Type] = "0";
            props[UiTooltips.Text] = tip;
        }

        return props;
    }

    /// <summary>
    /// Returns the current dye choice for a worn item with a mask and a visible control. An item nobody chose for shows the faction's colour only
    /// while it carries it: one with a colour of its own (a Thieves' Backpack, a looted uniform) reads as off under a chosen faction colour.
    /// </summary>
    internal bool? DyeState(InventoryItemView item)
    {
        if (player.GameDb?.Invoke() is not { } db || db.Find(item.Record) is not { } record) return null;
        if (!ItemColours.CanDye(db, record, item.Material)) return null;
        if (item.DyeEnabled.HasValue) return item.DyeEnabled;
        if (!ItemColours.IsExempt(record, playerFaction: true))
        {
            return item.Colour.Length == 0 || player.FactionWindow.FactionColour?.Invoke() is not { Length: > 0 } faction
                || string.Equals(item.Colour, faction, StringComparison.Ordinal);
        }

        return ItemColours.PerItem ? false : null;
    }

    /// <summary>
    /// Places the item dye button immediately below the slot eye. Its tooltip never inherits the visibility warning.
    /// </summary>
    void AddDyeToggle(List<UiControl> controls, CharacterSnapshot lead, UiControl slot, UiRect eye, float pad)
    {
        var item = lead.ItemGrid?.Items.FirstOrDefault(i => i.Section == slot.Name);
        if (item is null || DyeState(item) is not bool enabled) return;

        var bounds = eye with { Y = eye.Y + eye.Height + pad };
        var props = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NeedMouse"] = "true",
            [SlotHiddenProp] = enabled ? "false" : "true",
            ["TextAlign"] = "Center",
            [UiTooltips.Type] = "0",
            [UiTooltips.Text] = Loc.Tr("Faction colour"),
        };

        controls.Add(new UiControl(SlotTogglePrefix + "dye-" + slot.Name, "Button", bounds, enabled ? "+" : "-",
            DyeAction + slot.Name, "Kenshi_Button1Skin", true, props, default, Clip: slot.Clip));
    }

    /// <summary>
    /// Sizes the equipment slots and the main grid in cells, with their tile size.
    /// </summary>
    internal void ArrangeEquipmentGrid(List<UiControl> controls, InventoryView grid)
    {
        foreach (string section in new[] { "main", "backpack_attach", "back", "hip", "shirt", "head", "legs", "boots", "armour", "belt" })
        {
            int index = controls.FindIndex(c => c.Name == section);
            if (index < 0) continue;

            var slot = controls[index];
            var size = InventoryCommands.SectionSize(section);
            int columns = section == "main" ? grid.Width : size.Width;
            int rows = section == "main" ? grid.Height : size.Height;
            var bounds = slot.Bounds with { Width = columns * player.InventoryCell, Height = rows * player.InventoryCellHeight };
            controls[index] = slot with
            {
                Bounds = bounds,
                Properties = new Dictionary<string, string>(slot.Properties)
                {
                    ["TileSize"] = FormattableString.Invariant($"{player.InventoryCell} {player.InventoryCellHeight}"),
                    ["State"] = "normal",
                },
            };
        }
    }

    /// <summary>
    /// Adds the mods' equipment slots (<see cref="ModSlots"/>, docs/modding.md "Equipment slots") to a character window that has the belt slot: each
    /// a copy of the belt slot's widget, named by its section, sized in cells and placed at its offset from the window's top-left corner (or at the
    /// layout's own widget of that name, which it replaces), clipped to the window. A slot with a <see cref="ModSlot.Label"/> also gets a copy of
    /// the belt's caption (<c>lbBelt</c>) with that text, as far above the slot as the belt's is above the belt and centred on it.
    /// </summary>
    internal void AddModSlots(List<UiControl> controls)
    {
        if (ModSlots.All.Count == 0) return;
        int belt = controls.FindIndex(c => c.Name == "belt");
        if (belt < 0 || controls.FirstOrDefault(c => c.Type == "Window") is not { } window) return;

        var template = controls[belt];
        var caption = controls.FirstOrDefault(c => c.Name == "lbBelt");
        float cell = player.InventoryCell;
        string tile = FormattableString.Invariant($"{cell} {player.InventoryCellHeight}");

        // The belt's clip is its own panel's; a mod slot may lie anywhere in the window.
        var clip = window.Clip is { } c ? window.Bounds.Intersect(c) : window.Bounds;
        foreach (var slot in ModSlots.All)
        {
            var at = PlacedSlot(controls, slot.Section, ref belt)
                ?? new(window.Bounds.X + slot.X * player.UiScale, window.Bounds.Y + slot.Y * player.UiScale);
            var bounds = new UiRect(at.X, at.Y, slot.Width * cell, slot.Height * player.InventoryCellHeight);
            var properties = new Dictionary<string, string>(template.Properties) { ["TileSize"] = tile, ["State"] = "normal" };
            controls.Insert(++belt, template with { Name = slot.Section, Bounds = bounds, Clip = clip, Properties = properties });
            if (caption is not null && !string.IsNullOrWhiteSpace(slot.Label))
                controls.Insert(++belt, SlotLabel(caption, template.Bounds, bounds, slot, clip));
        }
    }

    /// <summary>
    /// A mod slot's caption: a copy of the belt's (<paramref name="caption"/>), named <c>&lt;section&gt;Label</c>, showing the slot's label
    /// (translated as the game's texts), centred over <paramref name="slot"/> at the belt caption's height above <paramref name="belt"/>.
    /// </summary>
    static UiControl SlotLabel(UiControl caption, UiRect belt, UiRect slot, ModSlot mod, UiRect clip)
    {
        float above = belt.Y - caption.Bounds.Y;
        float width = caption.Bounds.Width;
        var bounds = new UiRect(slot.X + (slot.Width - width) / 2, slot.Y - above, width, caption.Bounds.Height);

        return caption with { Name = mod.Section + "Label", Bounds = bounds, Caption = Loc.Tr(mod.Label!), Clip = clip };
    }

    /// <summary>
    /// The top-left corner of the window's own widget named <paramref name="section"/> (a replaced layout's place for a mod slot,
    /// docs/modding.md "Layout replacements"), which the slot takes the place of (removed, <paramref name="belt"/> kept on the belt); null when
    /// the layout has none.
    /// </summary>
    static System.Numerics.Vector2? PlacedSlot(List<UiControl> controls, string section, ref int belt)
    {
        int i = controls.FindIndex(c => c.Name == section);
        if (i < 0) return null;

        var at = new System.Numerics.Vector2(controls[i].Bounds.X, controls[i].Bounds.Y);
        controls.RemoveAt(i);
        if (i < belt) belt--;
        return at;
    }

    /// <summary>
    /// Whether the window leaves the main grid out: a shut one (<see cref="TrimAnimalWindow"/>) with nothing in it to take out. Goods that got into
    /// an animal's grid (its published view holds no death items) stay in reach (Meitou, #3633).
    /// </summary>
    internal static bool LeavesMainOut(CharacterSnapshot character) =>
        character.ClosedSlots.Contains("main") && character.ItemGrid?.Items.Any(i => i.Section == "main") != true;

    /// <summary>
    /// An inventory or loot window of an animal whose main grid is shut (<see cref="Simulation.Items.InventoryCommands.MainClosed"/>: alive, and
    /// the player's or not down) ends where its "-INVENTORY-" label would start, with no main grid, so its death items stay out of sight
    /// (<b>Observed</b>, original: a bought Garru with meat and skins in its save, a dog, and Trade on a caged own Bonedog, #1007).
    /// </summary>
    internal static void TrimAnimalWindow(List<UiControl> controls)
    {
        var window = controls.FirstOrDefault(c => c.Type == "Window");
        var label = controls.FirstOrDefault(c => c.Name == "MainSectionName");
        if (window is null || label is null) return;

        // The frame's pieces under the cut move up with the bottom edge; those crossing it (the sides, the panel, the window) shorten.
        float cut = label.Bounds.Y, shrink = window.Bounds.Y + window.Bounds.Height - cut;
        controls.RemoveAll(c => c.Name is "main" or "MainSectionName");
        for (int i = 0; i < controls.Count; i++)
        {
            var r = controls[i].Bounds;
            if (r.Y >= cut)
                controls[i] = controls[i] with { Bounds = r with { Y = r.Y - shrink } };
            else if (r.Y + r.Height > cut)
                controls[i] = controls[i] with { Bounds = r with { Height = Math.Max(0, r.Height - shrink) } };
        }
    }

    #endregion

    #region Grids

    /// <summary>
    /// Sizes a storage, research or backpack window from its original layout and the inventory's dimensions.
    /// </summary>
    internal void BindContainerGeometry(string id, UiBindings bindings, int columns, int rows, bool fixedTop = false)
    {
        // The fixed backpack's centred ARRANGE button keeps its layout width when the frame grows to fit the grid.
        int layoutWidth = fixedTop ? WidthAtReferenceAspect(1920) : player.Width;
        var geometry = new InventoryGeometry(player.FaithfulScreens.Layout(id), layoutWidth, player.Height,
            player.InterfaceScale, player.UiScale);
        geometry.FitContainer(new(columns * player.InventoryCell, rows * player.InventoryCellHeight), fixedTop);
        geometry.Bind(bindings);
    }

    /// <summary>
    /// Applies the inventory cell tile to the grid already positioned inside its frame. Generic inventories have no artificial height cap or scroll.
    /// </summary>
    internal void ArrangeContainerGrid(string id, List<UiControl> controls)
    {
        player.ScrollBars.InventoryScroll.Remove(id);
        player.ScrollBars.InventoryViews.Remove(id);
        player.ScrollBars.InventoryTracks.Remove(id);
        int index = controls.FindIndex(c => c.Name == "backpack_content");
        if (index < 0) return;

        var slot = controls[index];
        controls[index] = slot with
        {
            Properties = new Dictionary<string, string>(slot.Properties)
            {
                ["TileSize"] = FormattableString.Invariant($"{player.InventoryCell} {player.InventoryCellHeight}"),
            },
        };
    }

    #endregion

    #region Data panel

    /// <summary>
    /// The data panel's lines (<see cref="InventorySummaryLines"/>): the player's own animals show the Disguise and slave rows too
    /// (<b>Observed</b>, original: a Garru, a Pack Beast, an Iron Spider and a Bonedog of the player's squad).
    /// </summary>
    internal void AddInventorySummary(List<UiControl> controls, CharacterSnapshot lead)
    {
        string weight = ((int)(lead.ItemGrid?.TotalWeight ?? 0)).ToString(CultureInfo.InvariantCulture);   // truncated, as the original prints it
        if (lead.ItemGrid?.CarryCapacity is { } capacity) weight += "/" + ((int)capacity).ToString(CultureInfo.InvariantCulture);

        var (burdenWord, burdenColour) = BurdenText(lead.Hud?.Encumbrance ?? lead.ItemGrid?.Burden ?? 1);
        player.AddLines(controls, "datapanel", InventorySummaryLines(lead, weight, burdenWord, burdenColour), 20 * player.UiScale);
    }

    /// <summary>
    /// The data panel's lines (<c>FUN_1405d4260</c> mask 0xf, called through Character slot 40 for the window's owner, <b>Verified</b> by
    /// disassembly, docs/game/ui-screens.md): Total Weight and the burden row for every character; for a character of the player's faction also
    /// Disguise (no disguise: "None" and a "-" value on a blank-labelled row; the disguise percent is not simulated), Slave of (free: "-" greyed; a
    /// slave or escaped slave: its owner faction's name in Bad, no line without an owner) and Looks like slave (free: "-" greyed; else the level in
    /// percent, Bad above 10 %). A character of another faction has only the weight rows (and, for a trader, its money lines, not built).
    /// </summary>
    List<PlayerInterface.HudLine> InventorySummaryLines(CharacterSnapshot lead, string weight, string burdenWord, string? burdenColour)
    {
        var lines = new List<PlayerInterface.HudLine> { new(Loc.Tr("Total Weight:"), weight), new("", burdenWord, ValueColour: burdenColour) };
        if (!lead.IsPlayer) return lines;

        lines.AddRange(DisguiseLines(lead.Disguise));
        if (lead.Slave is not { } slave)
        {
            lines.Add(new(Loc.Tr("Slave of:"), "-", PlayerInterface.GreyColour, PlayerInterface.GreyColour, Loc.Tr("You are a free person.")));
            lines.Add(new(Loc.Tr("Looks like slave:"), "-", PlayerInterface.GreyColour, PlayerInterface.GreyColour, Loc.Tr("You are no slave.")));
            return lines;
        }

        if (slave.Owner.Length > 0)
            lines.Add(new(Loc.Tr("Slave of:"), slave.Owner, ValueColour: PlayerInterface.BadColour, Tooltip: Loc.Tr("The faction that owns you.")));

        string? looksColour = slave.Looks > 0.1f ? PlayerInterface.BadColour : null;
        string looksTip = Loc.Tr("How much you look like an escaped slave. Based on how you are dressed/undressed. "
            + "Wearing shackles and rags is a big giveaway. Try to avoid hanging around too long near people who may recognise you.");
        lines.Add(new(Loc.Tr("Looks like slave:"), Loc.Tr("{1,num}%", (int)(slave.Looks * 100)), ValueColour: looksColour, Tooltip: looksTip));
        return lines;
    }

    /// <summary>
    /// The Disguise row and the blank-labelled row under it (<c>FUN_1405d4260</c>, <b>Verified</b> strings, docs/game/ui-screens.md "Which lines"):
    /// the uniform faction's name (Main), else "None"; the tooltip "Not currently in disguise." at level 0, else the rows Clothing disguise (level %,
    /// Good), In secure location -25%, Same faction -40%, Slave owner recognition -50%, Someone knows me personally -80% (Bad, each multiplying the
    /// total), Disguise blown (seconds, Bad, total 0) and Total (Main). The second row: "-" at level 0, else the level in percent (Main) or Blown!
    /// (Bad) while blown.
    /// </summary>
    static IEnumerable<PlayerInterface.HudLine> DisguiseLines(DisguiseView? disguise)
    {
        if (disguise is not { Level: > 0 } d)
        {
            yield return new(Loc.Tr("Disguise:"), Loc.Tr("None"), Tooltip: Loc.Tr("Not currently in disguise."));
            yield return new("    ", "-");
            yield break;
        }

        float total = d.Level * 100;
        string clothing = ProductionWindows.GoodTag + Loc.Tr("{1,num}", (int)total) + "%";
        var rows = new List<(string, string)> { (Loc.Tr("Clothing disguise:"), clothing) };
        void Factor(bool on, string label, string text, float mult)
        {
            if (!on) return;

            total *= mult;
            rows.Add((Loc.Tr(label), ProductionWindows.BadTag + text));
        }

        Factor(d.Secure, "In secure location:", "-25%", 0.75f);
        Factor(d.SameFaction, "Same faction:", "-40%", 0.6f);
        Factor(d.SlaveOwner, "Slave owner recognition:", "-50%", 0.5f);
        Factor(d.KnowsMe, "Someone knows me personally:", "-80%", 0.2f);
        if (d.Blown > 0)
        {
            total = 0;
            int secs = (int)d.Blown;
            rows.Add((Loc.Tr("Disguise blown:"), ProductionWindows.BadTag + Loc.Tr(secs == 1 ? "{1,num} sec" : "{1,num} secs", secs)));
        }

        rows.Add((Loc.Tr("Total:"), $"{TooltipRuntime.MainTag}{Loc.Tr("{1,num}", (int)total)}%"));
        yield return new(Loc.Tr("Disguise:"), d.Faction.Length > 0 ? d.Faction : Loc.Tr("None"),
            ValueColour: d.Faction.Length > 0 ? PlayerInterface.MainColour : null, TooltipRows: rows);
        yield return d.Blown > 0
            ? new("    ", Loc.Tr("Blown!"), ValueColour: PlayerInterface.BadColour)
            : new("    ", Loc.Tr("{1,num}%", (int)(d.Level * 100)), ValueColour: PlayerInterface.MainColour);
    }

    /// <summary>
    /// The burden row under Total Weight (<c>FUN_1405d4260</c>, <b>Verified</b> by decompile): by the carry speed factor (1 unburdened), at least
    /// 0.95 "-Weightless", 0.75 "-Lightweight", 0.5 "-Moderate" (Main colour), 0.1 "-Heavy", below "-Overloaded" (both Bad colour).
    /// </summary>
    internal static (string Text, string? Colour) BurdenText(float factor) => factor switch
    {
        >= 0.95f => (Burden("Weightless"), null),
        >= 0.75f => (Burden("Lightweight"), null),
        >= 0.5f => (Burden("Moderate"), PlayerInterface.MainColour),
        >= 0.1f => (Burden("Heavy"), PlayerInterface.BadColour),
        _ => (Burden("Overloaded"), PlayerInterface.BadColour),
    };

    /// <summary>
    /// A burden word with the original's leading dash, the dash being the panel's and the word the catalog's ("Weightless" is a msgid).
    /// </summary>
    static string Burden(string word) => "-" + Loc.Tr(word);

    #endregion
}
