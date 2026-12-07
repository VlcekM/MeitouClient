using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Meitou.Game.Ui;

/// <summary>
/// The item slots of the code mods' windows (docs/modding.md "Item slots"; <see cref="UiWindowBind.ItemSlot"/>): each shows a section of a mod's
/// container (<see cref="ContainerSection"/>) at the window's own cell size, its item lifted and placed as the inventory windows' are
/// (<see cref="InventoryWindows"/>). The world publishes the sections of the containers the open windows name (<see cref="ShowContainers"/>).
/// The windows' lines (<see cref="UiWindowBind.Line"/>) are drawn with them.
/// </summary>
sealed class ModWindowSlots(PlayerInterface player)
{
    /// <summary>
    /// A slot as drawn this arrangement: its declaration, its number among its window's, its place on screen and what the world published of
    /// its section.
    /// </summary>
    internal sealed record Drawn(UiItemSlot Slot, int Number, UiRect Bounds, UiRect Clip, ContainerSectionView View)
    {
        /// <summary>
        /// One cell's size on screen.
        /// </summary>
        internal Vector2 Cell => new(Bounds.Width / View.Section.Width, Bounds.Height / View.Section.Height);
    }

    /// <summary>
    /// The control property of a slot's item cell: its slot's number.
    /// </summary>
    internal const string ItemProperty = "ModSlotItem";

    /// <summary>
    /// The slots each window declared at its last binding, by screen.
    /// </summary>
    readonly Dictionary<string, IReadOnlyList<UiItemSlot>> _declared = new(StringComparer.Ordinal);

    /// <summary>
    /// The lines each window declared at its last binding, by screen.
    /// </summary>
    readonly Dictionary<string, IReadOnlyList<UiWindowLine>> _lines = new(StringComparer.Ordinal);

    /// <summary>
    /// The slots each window drew at the last arrangement, by screen.
    /// </summary>
    readonly Dictionary<string, List<Drawn>> _drawn = new(StringComparer.Ordinal);

    /// <summary>
    /// The containers last told to the simulation (<see cref="ShowContainers"/>), and the world they were told to.
    /// </summary>
    (string[] Sites, object? World) _sent = ([], null);

    /// <summary>
    /// The lifted-cell code of the item at <paramref name="index"/> in a mod container (<see cref="InventoryWindows.Lifted"/>): below the
    /// machine windows' codes, which share the container's <see cref="ItemOwner"/>.
    /// </summary>
    internal static int LiftCode(int index) => -1 - index;

    /// <summary>
    /// The slots and lines <paramref name="screen"/> declared at this binding (none: it has none).
    /// </summary>
    internal void Declare(string screen, IReadOnlyList<UiItemSlot> slots, IReadOnlyList<UiWindowLine> lines)
    {
        if (lines.Count > 0) _lines[screen] = lines;
        else
            _lines.Remove(screen);

        if (slots.Count > 0) _declared[screen] = slots;
        else
            Forget(screen);
    }

    /// <summary>
    /// Drops a window's slots.
    /// </summary>
    void Forget(string screen)
    {
        _declared.Remove(screen);
        _drawn.Remove(screen);
    }

    /// <summary>
    /// A text's size on one line in a font resource at a share of the interface's text size, in screen pixels (zero before the painter is made):
    /// what <see cref="UiWindowBind.TextSize"/> answers with.
    /// </summary>
    internal Vector2 Measure(string font, string text, float textScale)
    {
        if (player.UiPainter?.MeasureText(font, text, player.Height, 0, player.StandardPixels, textScale * player.UiScale) is not { } size)
            return Vector2.Zero;

        return new(size.Width, size.Height);
    }

    /// <summary>
    /// Once an arrangement: the slots of closed windows go, and the world is told which containers the open ones show when that changed.
    /// </summary>
    internal void Sync()
    {
        foreach (string screen in _lines.Keys.Where(s => !player.ModWindows.IsOpen(s)).ToArray()) _lines.Remove(screen);
        if (_declared.Count == 0 && _sent.Sites.Length == 0) return;

        foreach (string screen in _declared.Keys.Where(s => !player.ModWindows.IsOpen(s)).ToArray()) Forget(screen);

        string[] sites =
        [
            .. _declared.Values.SelectMany(slots => slots)
                .Select(s => s.Site)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
        var world = player.Session.World;
        if (ReferenceEquals(world, _sent.World) && sites.AsSpan().SequenceEqual(_sent.Sites)) return;

        _sent = (sites, world);
        player.Say(new ShowContainers(sites) { Tick = world.Tick });
    }

    /// <summary>
    /// Whether an open mod window shows a slot of the container <paramref name="from"/> names.
    /// </summary>
    internal bool Shows(ItemOwner from) =>
        from.Holder == ItemHolder.Site && _declared.Values.Any(slots => slots.Any(s => s.Site == from.Site));

    /// <summary>
    /// Whether <paramref name="screen"/> is a mod window with slots.
    /// </summary>
    internal bool Has(string screen) => _declared.ContainsKey(screen);

    /// <summary>
    /// The drawn slot of <paramref name="screen"/> under <paramref name="p"/>, the last drawn first; null for none.
    /// </summary>
    internal Drawn? SlotAt(string screen, Vector2 p) =>
        _drawn.GetValueOrDefault(screen)?.LastOrDefault(d => d.Bounds.Contains(p.X, p.Y) && d.Clip.Contains(p.X, p.Y));

    /// <summary>
    /// The slot and item an item cell's <see cref="ItemProperty"/> code names in <paramref name="screen"/>; null when it is gone.
    /// </summary>
    internal (Drawn Slot, InventoryItemView Item)? ItemOf(string screen, string code)
    {
        int number = int.Parse(code, CultureInfo.InvariantCulture);
        if (_drawn.GetValueOrDefault(screen)?.FirstOrDefault(d => d.Number == number) is not { View.Item: { } item } slot) return null;

        return (slot, item);
    }

    /// <summary>
    /// Adds the lines and slots of mod window <paramref name="screen"/> to its controls.
    /// </summary>
    internal void AddContent(string screen, List<UiControl> controls)
    {
        bool lined = _lines.TryGetValue(screen, out var lines);
        bool slotted = _declared.TryGetValue(screen, out var slots);
        if (!lined && !slotted) return;
        if ((controls.FirstOrDefault(c => c.Type == "Window") ?? controls.FirstOrDefault()) is not { } window) return;

        var clip = window.Clip is { } c ? window.Bounds.Intersect(c) : window.Bounds;
        if (lined) AddLines(screen, controls, lines!, window, clip);
        if (slotted) AddSlots(screen, controls, slots!, window, clip);
    }

    /// <summary>
    /// The layout control a slot or line is placed from: the one <paramref name="anchor"/> names, else the window.
    /// </summary>
    static UiControl AnchorOf(List<UiControl> controls, string anchor, UiControl window) =>
        anchor.Length > 0 ? controls.FirstOrDefault(a => a.Name == anchor) ?? window : window;

    /// <summary>
    /// A window's lines, each a <see cref="Rendering.Ui.UiPainter.LineType"/> control between its two points.
    /// </summary>
    void AddLines(string screen, List<UiControl> controls, IReadOnlyList<UiWindowLine> lines, UiControl window, UiRect clip)
    {
        float scale = player.UiScale;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var origin = AnchorOf(controls, line.Anchor, window).Bounds;
            var from = new Vector2(origin.X, origin.Y) + line.From * scale;
            var to = new Vector2(origin.X, origin.Y) + line.To * scale;
            float width = MathF.Max(1, line.Width * scale);
            var (low, high) = (Vector2.Min(from, to) - new Vector2(width), Vector2.Max(from, to) + new Vector2(width));
            var properties = new Dictionary<string, string>
            {
                [Rendering.Ui.UiPainter.LineFrom] = FormattableString.Invariant($"{from.X} {from.Y}"),
                [Rendering.Ui.UiPainter.LineTo] = FormattableString.Invariant($"{to.X} {to.Y}"),
                [Rendering.Ui.UiPainter.LineWidth] = width.ToString(CultureInfo.InvariantCulture),
            };
            controls.Add(new($"{screen}-line-{i}", Rendering.Ui.UiPainter.LineType, new(low.X, low.Y, high.X - low.X, high.Y - low.Y), "", "", "",
                true, properties, line.Colour, Pickable: false, Clip: clip));
        }
    }

    /// <summary>
    /// A window's slots: each published section's grid and its item's cell. A slot whose section the world has not
    /// published (yet, or its container is gone) is left out.
    /// </summary>
    void AddSlots(string screen, List<UiControl> controls, IReadOnlyList<UiItemSlot> slots, UiControl window, UiRect clip)
    {
        var drawn = new List<Drawn>(slots.Count);
        _drawn[screen] = drawn;
        var published = player.Session.CurrentSnapshot.ContainerSections;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var view = published.FirstOrDefault(v => v.Site == slot.Site)?.Sections.FirstOrDefault(s => s.Section.Name == slot.Section);
            if (view is null) continue;

            var anchor = AnchorOf(controls, slot.Anchor, window);
            var cell = slot.Cell > 0 ? new Vector2(slot.Cell * player.UiScale) : player.InventoryCellSize;
            var bounds = new UiRect(anchor.Bounds.X + slot.X * player.UiScale, anchor.Bounds.Y + slot.Y * player.UiScale,
                view.Section.Width * cell.X, view.Section.Height * cell.Y);
            var placed = new Drawn(slot, i, bounds, clip, view);
            drawn.Add(placed);
            AddSlot(screen, controls, placed);
        }
    }

    /// <summary>
    /// One slot's controls: its frame, its grid (the inventory slot skin tiled at the slot's cell), then its item centred at that cell size, or
    /// its tint while empty.
    /// </summary>
    void AddSlot(string screen, List<UiControl> controls, Drawn slot)
    {
        var cell = slot.Cell;
        var properties = new Dictionary<string, string>
        {
            ["TileSize"] = FormattableString.Invariant($"{cell.X} {cell.Y}"),
            ["State"] = "normal",
        };
        string name = $"{screen}-slot-{slot.Number}";
        var window = ItemOwner.AtSite(slot.Slot.Site);
        var item = slot.View.Item is { } lying && !player.InventoryWindows.Lifted(window, LiftCode(lying.Index)) ? lying : null;

        AddFrame(controls, name, slot);
        controls.Add(new(name, "Widget", slot.Bounds, "", "", "Kenshi_InventorySlotSkin", true, properties, default, Clip: slot.Clip));
        if (item is null)
        {
            if (slot.Slot.Tint is { } tint)
            {
                controls.Add(new(name + "-tint", "Widget", slot.Bounds, "", "", "", true, new Dictionary<string, string>(), tint, Pickable: false,
                    Clip: slot.Clip));
            }

            return;
        }

        var b = slot.Bounds;
        var size = new Vector2(item.Width, item.Height) * cell;
        var area = new UiRect(b.X + (b.Width - size.X) / 2, b.Y + (b.Height - size.Y) / 2, size.X, size.Y);
        var tip = TooltipRuntime.ItemTip.Of(item) with { Owner = window, Index = item.Index };
        player.ItemCells.AddItemCell(controls, $"{name}-item", area, item.Record, item.Material, item.Name, item.Quantity, tip, ItemProperty,
            slot.Number, b.Intersect(slot.Clip), charge: item.Charge, colour: item.Colour, rotated: item.Rotated);
    }

    /// <summary>
    /// A slot's frame (<see cref="UiItemSlot.Frame"/>): four bars round its cells.
    /// </summary>
    void AddFrame(List<UiControl> controls, string name, Drawn slot)
    {
        if (slot.Slot.Frame is not { } colour) return;

        float w = MathF.Max(1, MathF.Round(slot.Slot.FrameWidth * player.UiScale));
        var b = slot.Bounds;
        UiRect[] bars =
        [
            new(b.X - w, b.Y - w, b.Width + 2 * w, w), new(b.X - w, b.Y + b.Height, b.Width + 2 * w, w),
            new(b.X - w, b.Y, w, b.Height), new(b.X + b.Width, b.Y, w, b.Height),
        ];
        for (int i = 0; i < bars.Length; i++)
        {
            controls.Add(new($"{name}-frame-{i}", "Widget", bars[i], "", "", "", true, new Dictionary<string, string>(), colour, Pickable: false,
                Clip: slot.Clip));
        }
    }
}
