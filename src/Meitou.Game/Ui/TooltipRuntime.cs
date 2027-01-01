using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// The tooltip runtime (docs/game/ui-screens.md "Tooltips"). Any control can carry the original's user strings (<see cref="UiTooltips"/>); the
/// topmost control under a still pointer shows its tooltip after MyGUI's 0.5 s delay, laid out and placed as the original's <c>ToolTip</c> classes
/// do, in the original's skins (Faithful) or on the Meitou plate.
/// </summary>
sealed class TooltipRuntime(PlayerInterface player)
{
    #region Hover runtime

    /// <summary>
    /// The item records of the game data (for the item tooltip's lines); the host sets it.
    /// </summary>
    public Func<string, GameRecord?>? ItemRecordOf { get; set; }

    /// <summary>
    /// The line naming the mods a record comes from (<see cref="RecordModsText.Of(GameDatabase, GameRecord)"/>; "" none), for the item tooltip's
    /// last line; the host sets it.
    /// </summary>
    public Func<GameRecord, string>? RecordModsLine { get; set; }

    /// <summary>
    /// The "-Only for:" text of a special food record (<see cref="Meitou.Data.Gameplay.Bodies.SpecialFood.EatenBy"/>); the host sets it.
    /// </summary>
    public Func<string, string>? SpecialFoodRaces { get; set; }

    /// <summary>
    /// The combat tables (weapon and armour records); the host sets it.
    /// </summary>
    public Func<CombatDatabase?>? CombatOf { get; set; }

    /// <summary>
    /// The game's global damage multiplier (scales a crossbow's damage on its tooltip); the host sets it. Null: 1.
    /// </summary>
    public Func<float>? RangedDamageMultiplier { get; set; }

    /// <summary>
    /// The control property that makes an item cell show an item tooltip: the key of its <see cref="ItemTip"/>.
    /// </summary>
    internal const string ItemTipKey = "tooltip_item";

    /// <summary>
    /// The control property that puts an item cell's tooltip at the pointer instead of beside the window holding the cell (a window too wide for the
    /// tooltip to fit beside it, as the Items window is).
    /// </summary>
    internal const string PointerAnchor = "tooltip_at_pointer";

    /// <summary>
    /// The item tooltips by their <see cref="ItemTipKey"/>.
    /// </summary>
    internal readonly Dictionary<string, ItemTip> ItemTips = [];

    /// <summary>
    /// Reusable obstacle list for non-overlapping native HUD tooltip placement (avoids per-frame allocation).
    /// </summary>
    readonly List<UiRect> _nativeObstacles = new(24);

    /// <summary>
    /// The hovered widget of a native window, the one obstacle its tooltip keeps clear of (reused).
    /// </summary>
    readonly UiRect[] _widgetObstacle = new UiRect[1];

    /// <summary>
    /// The native tooltip text <see cref="_nativeLines"/> were parsed from (the arrangement runs several times a frame).
    /// </summary>
    string? _nativeSource;

    /// <summary>
    /// The rows of <see cref="_nativeSource"/>.
    /// </summary>
    IReadOnlyList<TooltipLine> _nativeLines = [];

    /// <summary>
    /// The mouse-over tooltip of the surface on top under the pointer (<see cref="Hud.HudComposer.TopSurface"/>): a native dock's or window's own,
    /// else the faithful control's. Characters get none: the original shows no name or goal over a character under the cursor (they appear in the
    /// information panel after a click; the character is only outlined, <see cref="PointerView.HoverTarget"/>).
    /// </summary>
    internal void AddHoverLabel(List<UiControl> controls)
    {
        // The HUD edit mode shows no tooltips.
        if (player.InventoryWindows.Held is not null || player.OrdersPanel.JobDrag is not null || player.Dragging
            || !player.CanMeasureUiText || player.NativeMeitouHud && player.HudComposer is { EditOverlay.Active: true })
            return;

        var top = player.NativeMeitouHud && player.HudComposer is { } hud ? hud.TopSurface : PointerSurface.None;
        if (top is not (PointerSurface.Dock or PointerSurface.Window) && TooltipTarget(controls) is { } hit)
        {
            AddControlTooltip(controls, hit);
            return;
        }

        if (top != PointerSurface.Faithful) AddNativeTooltip(controls, top);
    }

    /// <summary>
    /// The native Meitou HUD's tooltip for the widget under the pointer, placed beside it. A dock's keeps clear of the other docks and windows; a
    /// window's keeps clear of the widget only, so it stays by the widget over the window. None while a native widget holds the pointer (MyGUI
    /// hides tooltips while the mouse is captured).
    /// </summary>
    void AddNativeTooltip(List<UiControl> controls, PointerSurface top)
    {
        if (!player.NativeMeitouHud || player.HudComposer is not { HoveredTooltip: { Length: > 0 } tip, HoldsMouse: false } hud) return;

        UiRect? hovered = hud.HoveredRect is { Width: > 0, Height: > 0 } rect ? rect : null;
        if (hud.HoveredItem is { } item)
        {
            ShowItemTooltip(controls, ItemTip.Of(item), TooltipKind.Floating, hovered, NativeObstacles(controls, hud, top, hovered),
                hud.HoveredItemIcon);
            return;
        }

        var lines = NativeLines(tip);
        if (lines.Count == 0) return;

        PlaceTooltip(controls, lines, TooltipKind.Floating, hovered, avoidRects: NativeObstacles(controls, hud, top, hovered));
    }

    /// <summary>
    /// What a native tooltip keeps clear of: in a window only its hovered widget (none known: nothing), elsewhere every dock and window.
    /// </summary>
    IReadOnlyList<UiRect>? NativeObstacles(List<UiControl> controls, Hud.HudComposer hud, PointerSurface top, UiRect? hovered)
    {
        if (top != PointerSurface.Window) return NativeTooltipObstacles(controls, hud);
        if (hovered is not { } widget) return null;

        _widgetObstacle[0] = widget;
        return _widgetObstacle;
    }

    /// <summary>
    /// The rows of native tooltip <paramref name="tip"/>, parsed once while it stays the same.
    /// </summary>
    IReadOnlyList<TooltipLine> NativeLines(string tip)
    {
        if (string.Equals(tip, _nativeSource, StringComparison.Ordinal)) return _nativeLines;

        _nativeLines = ParseNativeTooltip(tip);
        _nativeSource = tip;
        return _nativeLines;
    }

    /// <summary>
    /// The tooltip of faithful control <paramref name="hit"/>, shown at once (the original has no MyGUI tooltip delay,
    /// <c>docs/game/ui-screens.md</c> "Timing") and placed by its class.
    /// </summary>
    void AddControlTooltip(List<UiControl> controls, UiControl hit)
    {
        if (hit.Properties.TryGetValue(ItemTipKey, out string? key) && ItemTips.TryGetValue(key, out var item))
        {
            ShowItemTooltip(controls, item, TooltipKind.Inventory, ItemWindow(controls, hit), null);
            return;
        }

        if (ResolveTooltip(hit) is not var (lines, kind) || lines.Count == 0) return;

        // A static tooltip is shown in a widget of its own (the class names it: "static:AIToolTip"); an item's sits beside the window holding the
        // item.
        UiRect? panel = kind == TooltipKind.Inventory ? ItemWindow(controls, hit) : null;

        if (kind == TooltipKind.Static)
        {
            string name = hit.Properties.GetValueOrDefault(UiTooltips.Class)![7..];
            if (controls.FirstOrDefault(c => c.Name == name) is not { } owner) return;

            panel = owner.Bounds;
        }

        PlaceTooltip(controls, lines, kind, panel);
    }

    /// <summary>
    /// The hovered item's tooltip, and with Item comparison (or Shift held) the matching worn item beside it and the number-row differences.
    /// </summary>
    void ShowItemTooltip(List<UiControl> controls, ItemTip item, TooltipKind kind, UiRect? panel, IReadOnlyList<UiRect>? avoidRects,
        bool showIcon = false)
    {
        ItemTip? wornTip = ItemComparison.Match(player, this, item) is { } match ? ItemTip.Of(match.Worn) : null;
        var lines = ItemLines(item);
        var icon = showIcon ? player.ItemCells.TryResolveIcon(item.Record, item.Material, item.Colour) : null;
        if (wornTip is null)
        {
            PlaceTooltip(controls, lines, kind, panel, avoidRects: avoidRects, icon: icon);
            return;
        }

        // The worn panel is a comparison, not a hover of that item: mods are not asked, so a source that rolls on First does not tag it.
        var wornLines = ItemLines(wornTip, mods: false);
        if (player.ItemComparisonDeltas)
        {
            bool prices = (item.Trade is null) == (wornTip.Trade is null);
            ItemComparison.AddDeltas(lines, wornLines, prices);
        }

        var hovered = PrepareTooltip(lines, kind, panel, avoidRects: null, icon: icon);
        if (hovered is null) return;

        wornLines.Insert(0, ItemComparison.EquippedHeading());
        var wornIcon = showIcon ? player.ItemCells.TryResolveIcon(wornTip.Record, wornTip.Material, wornTip.Colour) : null;
        var worn = PrepareTooltip(wornLines, TooltipKind.Inventory, null, icon: wornIcon);
        if (worn is null) return;

        // Both panels stay in the same order, hovered on the left and equipped on the right, whichever side of the window the pair takes.
        float gap = MathF.Round(8f * (player.Height / 1080f * player.InterfaceScale));
        UiRect? anchor = kind == TooltipKind.Fixed ? HudTooltipAnchor() : panel;
        float maxHeight = MathF.Max(hovered.Layout.Panel.Height, worn.Layout.Panel.Height);
        var (x, top) = UiTooltips.PlacePair(kind, anchor, player.Mouse, hovered.Layout.Panel.Width, worn.Layout.Panel.Width, maxHeight,
            player.Width, player.Height, gap, avoidRects);
        AddPreparedTooltip(controls, "tooltip", hovered with { Layout = hovered.Layout.MovedTo(x, top) }, null);
        AddPreparedTooltip(controls, "tooltip-compare", worn with { Layout = worn.Layout.MovedTo(x + hovered.Layout.Panel.Width, top) }, null);
    }

    /// <summary>
    /// The window an item cell lies in (the topmost window over the cell's centre), the anchor of its tooltip; null: none, the tooltip goes at the
    /// pointer.
    /// </summary>
    static UiRect? ItemWindow(IReadOnlyList<UiControl> controls, UiControl cell)
    {
        if (cell.Properties.ContainsKey(PointerAnchor)) return null;

        float x = cell.Bounds.X + cell.Bounds.Width / 2, y = cell.Bounds.Y + cell.Bounds.Height / 2;
        for (int i = controls.Count - 1; i >= 0; i--)
            if (controls[i].Type == "Window" && controls[i].Bounds.Contains(x, y)) return controls[i].Bounds;

        return null;
    }

    /// <summary>
    /// Whether <paramref name="c"/> carries a tooltip (its user strings or an item).
    /// </summary>
    internal static bool CarriesTooltip(UiControl c) => c.Properties.ContainsKey(UiTooltips.Type) || c.Properties.ContainsKey(ItemTipKey);

    /// <summary>
    /// The control whose tooltip is up: the topmost one under the pointer that takes the mouse, or a tooltip carrier above it that the hit test skips
    /// (a text row is no mouse target of its own). The widget under the pointer decides: one without a tooltip hides it, as the original's empty text
    /// does.
    /// </summary>
    UiControl? TooltipTarget(IReadOnlyList<UiControl> controls)
    {
        var top = MyGuiPresentation.HitTest(controls, player.Mouse.X, player.Mouse.Y);
        int from = 0;

        if (top is not null)
        {
            for (int i = controls.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(controls[i], top))
                {
                    from = i + 1;
                    break;
                }
            }
        }

        for (int i = controls.Count - 1; i >= from; i--)
        {
            var c = controls[i];

            // Chat text deliberately passes clicks through (NeedMouse=false). Only its painted name runs respond to hover.
            if (c.Name == Multiplayer.FaithfulChatPanel.LinesBox && c.Bounds.Contains(player.Mouse.X, player.Mouse.Y)
                && c.Clip?.Contains(player.Mouse.X, player.Mouse.Y) != false && player.ChatPanel.NameTip(c) is { } tip)
                return c with { Properties = Merged(c.Properties, UiTooltips.TextProperties(tip)) };

            if (CarriesTooltip(c) && MyGuiPresentation.Under(c, player.Mouse.X, player.Mouse.Y)) return c;
        }

        return top is not null && CarriesTooltip(top) ? top : null;
    }

    /// <summary>
    /// Collects all native HUD dock/panel rectangles and open MyGUI windows that a native HUD tooltip should avoid overlapping.
    /// </summary>
    IReadOnlyList<UiRect> NativeTooltipObstacles(List<UiControl> controls, Hud.HudComposer hud)
    {
        _nativeObstacles.Clear();
        var docks = hud.DockBounds;
        for (int i = 0; i < docks.Count; i++) _nativeObstacles.Add(docks[i]);
        for (int i = 0; i < controls.Count; i++)
            if (controls[i].Type == "Window" && controls[i].Bounds is { Width: > 0, Height: > 0 } b) _nativeObstacles.Add(b);
        return _nativeObstacles;
    }

    /// <summary>
    /// Splits a native Meitou HUD tooltip string (newline-separated rows, optional tab between key and value, optional colour tags)
    /// into <see cref="TooltipLine"/> entries for <see cref="PlaceTooltip"/>.
    /// </summary>
    static List<TooltipLine> ParseNativeTooltip(string raw)
    {
        var rows = new List<TooltipLine>();
        foreach (string line in raw.Split('\n'))
        {
            string[] parts = line.Split('\t', 2);
            var (text, tone) = UiTooltips.SplitTag(parts[0]);
            var (value, valueTone) = UiTooltips.SplitTag(parts.Length > 1 ? parts[1] : "");
            rows.Add(new(text, value, tone, valueTone));
        }

        return rows;
    }

    /// <summary>
    /// The rows of a control's tooltip and its class, from its user strings by <c>tooltip_type</c> (0 text, 1 rows, 2 data record, 4 map place).
    /// An item cell is shown by <see cref="AddControlTooltip"/> before this is reached.
    /// </summary>
    (IReadOnlyList<TooltipLine>, TooltipKind)? ResolveTooltip(UiControl hit)
    {
        var p = hit.Properties;
        var kind = p.GetValueOrDefault(UiTooltips.Class) switch
        {
            "fixed" => TooltipKind.Fixed,
            "inventory" => TooltipKind.Inventory,
            { } c when c.StartsWith("static:", StringComparison.Ordinal) => TooltipKind.Static,
            _ => TooltipKind.Floating,
        };

        switch (p.GetValueOrDefault(UiTooltips.Type))
        {
            case "0" or "1": return (UiTooltips.Lines(p), kind);
            case "2":
                // A game data record: its name (the original adds a town's faction, relations and residents; Meitou has the map's own tooltip for
                // those).
                return ItemRecordOf?.Invoke(p.GetValueOrDefault(UiTooltips.Data) ?? "") is { Name.Length: > 0 } record
                    ? ([new(record.ShownName())], kind)
                    : null;
            case "4":
                // A map place: its rows, one per line, the value after a tab.
                var rows = new List<TooltipLine>();

                foreach (string row in (p.GetValueOrDefault(UiTooltips.Data) ?? "").Split('\n'))
                {
                    string[] parts = row.Split('\t', 2);
                    var (text, tone) = UiTooltips.SplitTag(parts[0]);
                    var (value, valueTone) = UiTooltips.SplitTag(parts.Length > 1 ? parts[1] : "");
                    rows.Add(new(text, value, tone, valueTone));
                }

                return (rows, kind);
            default: return null;
        }
    }

    /// <summary>
    /// The tooltips' font.
    /// </summary>
    internal const string TooltipFont = "Kenshi_StandardFont_Medium";

    /// <summary>
    /// The texture name of the Meitou tooltip plate.
    /// </summary>
    const string TipPlate = "meitou:tooltip:plate";

    /// <summary>
    /// The baked plate's margin (shadow room) and the radius of its corners, in its own pixels (<see cref="MenuArt.TooltipSurface"/> at scale 1).
    /// </summary>
    const float TipPlateMargin = 8, TipPlateRadius = 10;

    /// <summary>
    /// A tooltip text in the active language; a bracketed heading keeps its brackets around the translated inside.
    /// </summary>
    static string TipTr(string text)
    {
        string whole = Loc.Tr(text);
        return whole != text || text.Length <= 2 || text[0] != '[' || text[^1] != ']' ? whole : "[" + Loc.Tr(text[1..^1]) + "]";
    }

    /// <summary>
    /// A tooltip key in the active language: tries an exact lookup first (for catalog entries that include their leading <c>-</c>, such as
    /// <c>-Max HP</c>), otherwise keeps any leading <c>-</c> indent mark and translates the rest through <see cref="TipTr"/>.
    /// </summary>
    static string TipKeyTr(string key)
    {
        if (!key.StartsWith('-')) return TipTr(key);

        string whole = Loc.Tr(key);
        return whole != key ? whole : "-" + TipTr(key[1..]);
    }

    /// <summary>
    /// The one way to translate a <see cref="TooltipLine"/> for display (used by both tooltips and panels that show <see cref="ItemLines"/> such as
    /// the Crafting tab); never translate <see cref="TooltipLine.Key"/> or <see cref="TooltipLine.Value"/> inline.
    /// </summary>
    internal static TooltipLine Translate(TooltipLine line) => !Loc.Translating ? line : line with
    {
        Key = TipKeyTr(line.Key),
        Value = TipTr(line.Value),
    };

    /// <summary>
    /// Lays the tooltip out with the painter's measuring and adds its panel, optional header icon, and text to <paramref name="controls"/>.
    /// </summary>
    internal UiRect PlaceTooltip(List<UiControl> controls, IReadOnlyList<TooltipLine> lines, TooltipKind kind, UiRect? given,
        string prefix = "tooltip", Vector2? point = null, IReadOnlyList<string?>? valueColours = null, IReadOnlyList<UiRect>? avoidRects = null,
        (Dictionary<string, string> Image, int Width, int Height)? icon = null)
    {
        if (PrepareTooltip(lines, kind, given, point, avoidRects, icon) is not { } prepared) return default;

        AddPreparedTooltip(controls, prefix, prepared, valueColours);
        return prepared.Layout.Panel;
    }

    /// <summary>
    /// A tooltip translated and laid out for the frame, ready to be added or moved as part of a comparison pair.
    /// </summary>
    sealed record PreparedTooltip(IReadOnlyList<TooltipLine> Lines, TooltipLayout Layout, bool Meitou, float Minimum, TooltipKind Kind,
        (Dictionary<string, string> Image, int Width, int Height)? Icon);

    /// <summary>
    /// Translates and lays out a tooltip at its default position; null when text cannot be measured.
    /// </summary>
    PreparedTooltip? PrepareTooltip(IReadOnlyList<TooltipLine> lines, TooltipKind kind, UiRect? given, Vector2? point = null,
        IReadOnlyList<UiRect>? avoidRects = null, (Dictionary<string, string> Image, int Width, int Height)? icon = null)
    {
        if (!player.CanMeasureUiText) return null;

        float minimum = player.TitleOpen ? 0 : player.StandardPixels;

        Vector2 Measure(string text, float wrap)
        {
            var size = player.MeasureUiText(TooltipFont, text, wrap, minimum)!.Value;
            return new(size.Width, size.Height);
        }

        UiRect? anchor = kind == TooltipKind.Fixed ? HudTooltipAnchor() : given;

        // The tooltip texts the code sets are messages of the game's catalog: shown in the active language (a row's "-" mark of an indented key
        // stays).
        if (Loc.Translating)
            lines = [.. lines.Select(Translate)];

        bool meitou = kind != TooltipKind.Static && player.UiMode == UiMode.Meitou && TooltipPlateReady();
        var iconSize = icon is { Width: > 0, Height: > 0 } resolved ? new Vector2(resolved.Width, resolved.Height) : default;
        var layout = UiTooltips.Arrange(lines, kind, player.Width, player.Height, point ?? player.Mouse, anchor, Measure, player.InterfaceScale,
            compact: meitou, avoidRects: avoidRects, iconSize: iconSize);

        return new(lines, layout, meitou, minimum, kind, icon);
    }

    /// <summary>
    /// Adds a prepared tooltip's panel, optional header icon and rows to <paramref name="controls"/>.
    /// </summary>
    void AddPreparedTooltip(List<UiControl> controls, string prefix, PreparedTooltip tip, IReadOnlyList<string?>? valueColours)
    {
        AddTooltipPanel(controls, tip.Kind, tip.Meitou, tip.Layout.Panel, prefix, player.UiScale);
        if (tip.Icon is { } tipIcon && tip.Layout.IconArea is { Width: > 0f, Height: > 0f } iconArea)
            AddTooltipIcon(controls, prefix, iconArea, tipIcon);

        AddTooltipRows(controls, tip.Lines, tip.Layout, prefix, tip.Meitou, tip.Minimum, valueColours);
    }

    /// <summary>
    /// Adds the tooltip's header item icon aspect-fitted and centred inside <paramref name="area"/>.
    /// </summary>
    static void AddTooltipIcon(List<UiControl> controls, string prefix, UiRect area, (Dictionary<string, string> Image, int Width, int Height) icon)
    {
        var box = Hud.MeitouPanelHelpers.FitAspect(area, icon.Width, icon.Height);
        controls.Add(new($"{prefix}-icon", "ImageBox", box, "", "", "", true, icon.Image, Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// The tooltip's background: none for a static one (the window's own panel draws it), the baked plate in Meitou mode, the text box skin for a
    /// floating one, else the floating panel with the parchment box in it.
    /// </summary>
    static void AddTooltipPanel(List<UiControl> controls, TooltipKind kind, bool meitou, UiRect panel, string prefix, float scale)
    {
        var none = Vector4.Zero;

        if (kind == TooltipKind.Static) { }   // drawn by the window's own panel
        else if (meitou)
        {
            float margin = TipPlateMargin * scale;
            var plate = new UiRect(panel.X - margin, panel.Y - margin, panel.Width + 2 * margin, panel.Height + 2 * margin);
            controls.Add(new($"{prefix}-plate", "ImageBox", plate, "", "", "", true,
                new Dictionary<string, string>
                {
                    ["ImageTexture"] = TipPlate,
                    ["ImageBorder"] = (TipPlateMargin + TipPlateRadius).ToString(CultureInfo.InvariantCulture),
                    ["ImageBorderScale"] = scale.ToString(CultureInfo.InvariantCulture)
                }, none, Pickable: false));
        }
        else if (kind == TooltipKind.Floating)
        {
            controls.Add(new($"{prefix}-panel", "Widget", panel, "", "", "Kenshi_GenericTextBoxSkin", true, new Dictionary<string, string>(), none,
                Pickable: false));
        }
        else
        {
            // Kenshi_FloatingPanelLight: the floating panel skin with the parchment box in it (inset 5 for the inventory's; the HUD's own panel keeps
            // 97.2 % of its height).
            controls.Add(new($"{prefix}-panel", "Widget", panel, "", "", "Kenshi_FloatingPanelSkin", true, new Dictionary<string, string>(), none,
                Pickable: false));
            var inner = kind == TooltipKind.Fixed ? panel with { Height = panel.Height * UiTooltips.FixedBoxFraction }
                : new UiRect(panel.X + 5 * scale, panel.Y + 5 * scale, Math.Max(0, panel.Width - 10 * scale), Math.Max(0, panel.Height - 10 * scale));
            controls.Add(new($"{prefix}-box", "Widget", inner, "", "", "Kenshi_GenericTextBoxSkin", true, new Dictionary<string, string>(), none,
                Pickable: false));
        }
    }

    /// <summary>
    /// Each row's key (left), value (right, left of the suffix; <paramref name="valueColours"/> overrides its colour per row) and suffix (right).
    /// </summary>
    void AddTooltipRows(List<UiControl> controls, IReadOnlyList<TooltipLine> lines, TooltipLayout layout, string prefix,
        bool meitou, float minimum, IReadOnlyList<string?>? valueColours)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var area = layout.Rows[i].Area;

            AddTipText(controls, prefix, "key", i, area, line.Key, "Left Top", line.KeyTone, meitou, line.KeyColour);
            float suffixWidth = line.Suffix.Length > 0 ? player.MeasureUiText(TooltipFont, line.Suffix, 0, minimum)?.Width ?? 0f : 0f;
            AddTipText(controls, prefix, "value", i, area with { Width = Math.Max(0, area.Width - suffixWidth) }, line.Value, "Right Top",
                line.ValueTone, meitou, valueColours is not null && i < valueColours.Count ? valueColours[i] ?? line.ValueColour : line.ValueColour);
            AddTipText(controls, prefix, "suffix", i, area, line.Suffix, "Right Top", line.SuffixTone, meitou);
        }
    }

    /// <summary>
    /// One unpickable, wrapping tooltip text named "prefix-part-row"; nothing for an empty text. <paramref name="colour"/> overrides the tone's; on
    /// the plate its inline tags take the plate's colours (<see cref="OnPlate"/>).
    /// </summary>
    static void AddTipText(List<UiControl> controls, string prefix, string part, int i, UiRect at, string text, string align, TooltipTone tone,
        bool meitou, string? colour = null)
    {
        if (text.Length == 0) return;

        controls.Add(new($"{prefix}-{part}-{i}", "TextBox", at, meitou ? OnPlate(text) : text, "", "", true,
            new Dictionary<string, string>
            {
                ["FontName"] = TooltipFont,
                ["TextAlign"] = align,
                ["WordWrap"] = "true",
                ["TextColour"] = colour ?? TipColour(tone, meitou),
            },
            Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// A <c>rrggbb</c> colour as MyGUI's "r g b" text.
    /// </summary>
    internal static string TipHex(string rgb) => string.Join(' ', Enumerable.Range(0, 3).Select(i => HexChannel(rgb, i)));

    /// <summary>
    /// Channel <paramref name="i"/> of a <c>rrggbb</c> colour as a fraction of 255 (up to three decimals).
    /// </summary>
    static string HexChannel(string rgb, int i) =>
        (int.Parse(rgb.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// The colour a tone takes: the original's own on its parchment (Faithful), the kit's matching colours on the plate (Meitou, docs/meitou-ui.md).
    /// </summary>
    internal static string TipColour(TooltipTone tone, bool plate) => tone switch
    {
        // The armour grades (ItemGrade0 to ItemGrade4 of kenshi_colours.xml) in both modes.
        TooltipTone.Grade0 => TipHex("666666"),
        TooltipTone.Grade1 => TipHex("d9ccbf"),
        TooltipTone.Grade2 => TipHex("4099b3"),
        TooltipTone.Grade3 => TipHex("66fc80"),
        TooltipTone.Grade4 => TipHex("fceb0d"),
        _ => plate ? PlateColour(tone) : ParchmentColour(tone),
    };

    /// <summary>
    /// A tone's colour on the Meitou plate (the kit's).
    /// </summary>
    static string PlateColour(TooltipTone tone) => TipHex(PlateRgb(tone));

    /// <summary>
    /// A tone's <c>rrggbb</c> on the Meitou plate: the one table of the plate's tooltip colours, for the rows' tones and their inline tags alike.
    /// </summary>
    static string PlateRgb(TooltipTone tone) => tone switch
    {
        TooltipTone.Title => "d9ceb8",
        TooltipTone.Bad or TooltipTone.BadBright => "bf4834",
        TooltipTone.Good => "a8b774",
        TooltipTone.Grey or TooltipTone.GreyBright => "777777",
        TooltipTone.Cyan => "c4a062",
        _ => "afa68b",
    };

    /// <summary>
    /// <paramref name="text"/> with each inline tag of a tooltip tone (<see cref="UiTooltips.ToneOf"/>, the original's parchment colours) in that
    /// tone's plate colour, as a row's own tone is; any other tag and <c>##</c> stay as written (<see cref="MyGuiTextTags"/>).
    /// </summary>
    static string OnPlate(string text)
    {
        if (!text.Contains('#')) return text;

        var result = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            result.Append(text[i]);
            if (text[i] != '#') continue;
            if (i + 1 < text.Length && text[i + 1] == '#')
            {
                result.Append('#');
                i++;
                continue;
            }

            var tone = i + 7 <= text.Length ? UiTooltips.ToneOf(text.Substring(i, 7)) : TooltipTone.Default;
            if (tone == TooltipTone.Default) continue;
            result.Append(PlateRgb(tone));
            i += 6;
        }

        return result.ToString();
    }

    /// <summary>
    /// A tone's colour on the original's parchment.
    /// </summary>
    internal static string ParchmentColour(TooltipTone tone) => tone switch
    {
        TooltipTone.Main => PlayerInterface.MainColour,
        TooltipTone.Ink => MyGuiColours.InkText,
        TooltipTone.Title => PlayerInterface.TitleColour,
        TooltipTone.Bad => PlayerInterface.BadColour,
        TooltipTone.BadBright => PlayerInterface.BadBrightColour,
        TooltipTone.Good => PlayerInterface.GoodColour,
        TooltipTone.Grey => PlayerInterface.GreyColour,
        TooltipTone.GreyBright => TipHex("777777"),
        TooltipTone.Cyan => TipHex("14ffdc"),
        _ => MyGuiColours.InkText,
    };

    /// <summary>
    /// Bakes the Meitou tooltip plate once (rust under the kit's tint, rounded, with its drop shadow; drawn nine-sliced).
    /// </summary>
    bool TooltipPlateReady()
    {
        if (player.UiTextures is not { } textures) return false;
        if (textures.HasTexture(TipPlate)) return true;
        if (player.UiAtlas() is not { } uiAtlas) return false;

        textures.SetImage(TipPlate, MenuArt.TooltipSurface(uiAtlas, 96, 96, 1), srgb: false);
        return true;
    }

    /// <summary>
    /// The HUD's <c>TooltipPanel</c> (the <c>ToolTipFixed</c> anchor, <c>FUN_14072d3b0</c>): the tooltip grows up from its bottom edge, starting at
    /// its left.
    /// </summary>
    UiRect HudTooltipAnchor() =>
        player.FaithfulHud.Find("TooltipPanel") is { } panel
            ? player.HudPanelRect(panel)
            : new(0.319792f * player.Width, 0.712963f * player.Height, 0.208333f * player.Width, 0.0666667f * player.Height);

    #endregion

    #region HUD tooltips

    // ---- HUD tooltips (FUN_14072b540, FUN_14072d3b0: Verified) ----

    /// <summary>
    /// The colour tags of the bounty rows and accent hints (kenshi_colours.xml Main, Title, Greyed, Cyan; FUN_1405d2da0's static strings).
    /// </summary>
    internal const string MainTag = "#afa68b", TitleTag = "#492620", GreyTag = "#444444", CyanTag = "#14ffdc";

    /// <summary>
    /// The texts the HUD's builders hand to the type 0 setter (<c>FUN_140920fe0</c>) per widget; the Sneak button's is two strings joined.
    /// </summary>
    static readonly (string Widget, string Text)[] HudTips =
    [
        ("OrdersBlockButton", "This will toggle the selected characters into defensive combat mode. When in defensive mode, a character will focus "
            + "purely on staying alive and will gain 20 to his melee defense skill. However he will not attempt to make any attacks. This is handy "
            + "for keeping your weaker characters alive when they are outclassed."),
        ("OrdersHoldButton", "HOLD POSITION means that the selected character won't run off to fight enemies, even to protect his allies.  He will "
            + "hold his position and only attack any enemy that comes into close range.  He will still use a crossbow normally, but won't move "
            + "around obstacles to get a shot.  Use this setting to tactically position fighters, or just to keep non-combatants away from the "
            + "fighting."),
        ("OrdersPassiveButton", "In non-combat mode a character will never initiate combat, even if his allies are fighting or need help. He will "
            + "only fight when directly attacked, and is less likely to be targeted by enemies."),
        ("OrdersChaseButton", "If this is disabled then the character won't do any of the jobs listed."),
        ("OrdersTauntButton", "The character will make himself offensive, noisy and conspicuous in an attempt to draw more of the enemy to attack "
            + "him. Using this enables your experienced and well armoured characters to draw trouble away from your more vulnerable ones."),
        ("OrdersRangedButton", "If enabled then the character will prioritise ranged attacks, melee will be a last resort."),
        ("OrdersSneakButton", "Activates sneak mode so the character will try to go unnoticed.\nIf the character is unconscious, when he wakes up he "
            + "will stay down on the ground and crawl to avoid detection."),
        ("OrdersMedicButton", "Pressing this button will order your selected characters to automatically heal everyone else in the squad, including "
            + "themselves. They will need a medkit in their inventory."),
        ("OrdersRescueButton", "This will order your selected characters to pick up all your wounded allies. If you own any buildings nearby, they "
            + "will take the wounded and put them in beds. Make sure to heal their wounds first."),
        ("OrdersProspectButton", "This will give you information on the richness of resources at your location. Stone, iron, water, fertility... "
            + "It's important to check for these things before building an outpost."),
        ("ShortcutInventoryButton", "Open character inventory"),
        ("ShortcutStatsButton", "Open character status window"),
        ("ShortcutMapButton", "Open world map"),
        ("ShortcutTechButton", "Open research window"),
        ("ShortcutSquadButton", "Open squad management window"),
        ("ShortcutHelpButton", "Open help window"),
        ("BuildButton", "Opens the BUILD menu.  Here you can place buildings and start your own outpost anywhere in the world, but you should choose "
            + "a safe area and check availability of resources using the PROSPECT button. You will also need building materials to finish "
            + "construction."),
        ("FloorArrowUp", "Change the selected floor, use to move to a certain floor of a building, 0 is ground floor (also: Page Up key)"),
        ("FloorArrowDown", "Change the selected floor, use to move to a certain floor of a building, 0 is ground floor (also: Page Down key)"),
    ];

    /// <summary>
    /// Meitou's English lines under a HUD widget's tooltip (<see cref="HudTips"/>), for what the original's widget does not do: the JOBS toggle's
    /// right click (<see cref="OrdersPanel.RightClick"/>). Translated where shown, as the tooltip's own text.
    /// </summary>
    static readonly (string Widget, string Line)[] HudTipLines =
    [
        ("OrdersChaseButton", "Right click turns off every job, even those that keep running while this is off."),
    ];

    /// <summary>
    /// <see cref="HudTips"/>' user strings, made once: bound as they are to a widget without properties of its own (the bindings only read them). A
    /// widget with a line of <see cref="HudTipLines"/> gets two rows, the original's text and that line in grey (the body tone is too faint on the
    /// fixed tooltip's paper).
    /// </summary>
    static readonly (string Widget, Dictionary<string, string> Tip)[] HudTipProperties =
        [.. HudTips.Select(t => (t.Widget, HudTipLine(t.Widget) is { } line
            ? UiTooltips.RowProperties([(t.Text, ""), (GreyTag + line, "")], "fixed")
            : UiTooltips.TextProperties(t.Text, "fixed")))];

    /// <summary>
    /// Meitou's English line under the HUD widget <paramref name="widget"/>'s tooltip (<see cref="HudTipLines"/>), or <c>null</c>.
    /// </summary>
    internal static string? HudTipLine(string widget)
    {
        foreach (var (name, line) in HudTipLines)
            if (name == widget) return line;
        return null;
    }

    /// <summary>
    /// The original's English tooltip text for the HUD widget <paramref name="widget"/> (<see cref="HudTips"/>), or <c>null</c> when it has none.
    /// </summary>
    internal static string? HudTip(string widget)
    {
        foreach (var (name, text) in HudTips)
            if (name == widget) return text;
        return null;
    }

    /// <summary>
    /// The widgets the bounty rows' tooltip goes on.
    /// </summary>
    static readonly string[] BountyWidgets = ["BountyPanel", "BountyText"];

    /// <summary>
    /// A selected building's status word (the medical header) and the tooltip the building classes give it (<b>Observed</b>: the strings of the
    /// <c>vfunc_114</c> status functions, a title followed by its text; the machine classes' words, Meitou applies them to every building).
    /// </summary>
    internal static string? BuildingStatusTip(string status, Simulation.Production.MachineSnapshot? machine) => status switch
    {
        "Working" => WorkingTip(machine),
        "Switched off" => "This machine is switched off.",
        "Out of fuel" => "It has ran out of fuel. Find some more fuel and fill it up.",
        "No Wind" => "There is currently not enough wind to drive the machine.",
        "Fully Charged" => "This battery is fully charged.",
        "Empty" => "This battery is flat, it needs to be charged up.",
        "Charging" => "This battery is being charged.",
        "Draining" => "This battery is in use and being drained of its power.",
        "Stored" => "This battery is not in use.",
        "Collecting" => "Rain is being collected.",
        "Not Raining" => "It is not raining. Nothing to collect.",
        "Normal" => "Building is in good condition.",
        "Reloading..." => "Turret is currently reloading.",
        "Unused" => "Nobody is manning this turret.",
        "Tracking" => "Gunner is tracking a target, about to take a shot.",
        "Ready" => "Turret is ready to fire.",
        "Under construction" => "This machine is currently under construction.",
        "Broken" => "This machine has broken down as a result of damage. Send one of your engineers to repair it.",
        "Output full" when machine?.Farm is not null => "The output is full. Empty out the items and put them in a storage box or something.",
        "Output full" => "The machine output is full. Empty out the items and put them in a storage box or something.",
        "Out of resource" => "The machine has run out of raw materials to work with. Find some more and fill it up.",
        "Growing" => "Your crops are growing nicely. You don't have to do anything.",
        "No water" => "Out of water. Growth rate will be significantly reduced and your plants may die.",
        "Ready to harvest" => "Nobody is working at this farm at the present moment, you need to hurry up and harvest them before they die.",
        "No power" => "This machine needs electricity to function. You either need to build generators, or you are out of fuel / there is no wind.",
        "No workers" => "Nobody is working at this machine at the present moment, so nothing is getting done.",
        _ => null,
    };

    /// <summary>
    /// The Working word's tooltip (slot 168, <c>FUN_1403094b0</c>): with rated output P = power output + research above 0 the share is the output now
    /// over P, else with a demand the granted share of it; at most 0.9 it names that share (Title tag, the whole percent, then ink), else, or with
    /// neither, "This machine is working fine.". The output now of a generator that reads Working is health x P (<c>FUN_140297760</c>), so its share
    /// is the health; a wind generator's is that x the blades' share, 0 when under 1 unit (<c>FUN_140297810</c>).
    /// </summary>
    static string WorkingTip(Simulation.Production.MachineSnapshot? machine)
    {
        float health = machine?.Efficiency?.Health ?? 1;
        float? share = machine?.Power switch
        {
            { Kind: Simulation.Production.PowerKind.Generator } when machine.Wind is { } w => w.Share * health * w.Rated < 1 ? 0 : w.Share * health,
            { Kind: Simulation.Production.PowerKind.Generator } => health,
            { Kind: Simulation.Production.PowerKind.Consumer, Demand: > 0 } p => p.Granted / p.Demand,
            _ => null,
        };
        return share is <= 0.9f and { } s
            ? Loc.Tr("This machine is working fine, but due to low power is only operating at {1}{2,num}% {3}of its full potential.", TitleTag,
                (int)(s * 100), ProductionWindows.InkTag)
            : Loc.Tr("This machine is working fine.");
    }

    /// <summary>
    /// The bounty panel's tooltip rows (<c>FUN_1405d2da0</c>, docs/game/ui-screens.md section 4): per faction its name and <c>c.{1,num}</c> (Main for
    /// the local faction, else Greyed), <c>-Wanted For: </c> with the first four crimes and a <c> </c> row with the rest; then the imprisonment row,
    /// or a rule, the turn-in line and the local faction's expiry. <paramref name="everyExpiry"/> (Meitou UI): each faction's expiry under its own
    /// rows instead, none for a prisoner.
    /// </summary>
    List<(string Key, string Value)> BountyRows(IReadOnlyList<BountyLine> bounties, PrisonView? prison, bool everyExpiry, bool claimsOnly)
    {
        var rows = new List<(string, string)>();

        foreach (var bounty in bounties)
        {
            if (claimsOnly && bounty.Claim == BountyClaim.None) continue;

            // The null key's entry has no row (the loop skips a null key); it counts only for the largest and the local bounty.
            if (bounty.FactionIndex == BountyLedger.NoFaction) continue;

            string tone = bounty.Local ? MainTag : GreyTag;
            rows.Add((tone + player.ShownFactionName(bounty.Faction), tone + Loc.Tr("c.{1,num}", bounty.Amount)));
            if (bounty.Claim != BountyClaim.None) rows.Add((MainTag + ClaimNotice(bounty.Claim), ""));
            if (claimsOnly) continue;

            string wanted = bounty.Local ? "" : GreyTag;
            var crimes = bounty.Crimes.Split(", ", StringSplitOptions.RemoveEmptyEntries);
            if (crimes.Length > 0)
                rows.Add((wanted + Loc.Tr("-Wanted For:") + " ", wanted + string.Join(", ", crimes.Take(4))));
            if (crimes.Length > 4) rows.Add((" ", wanted + string.Join(", ", crimes.Skip(4))));

            // No expiry for a prisoner (#1064): the original's panel prints none then, and the lifetime's sweep is skipped in a cage
            // (FUN_1405cbb80), so a prisoner's hours left run below zero and read like a sentence that is over.
            if (everyExpiry && prison is null) rows.Add((BountyExpiry(bounty), ""));
        }

        if (claimsOnly) return rows;

        if (prison is { } p)
        {
            int left = (int)Math.Ceiling(p.HoursLeft);
            rows.Add(p.Sentence >= 2000 ? (Loc.Tr("Imprisoned, sentence time:"), TitleTag + Loc.Tr("FOREVER"))
                : left > 0 ? (Loc.Tr("Imprisoned, sentence time remaining:"), TitleTag + Loc.Tr(left == 1 ? "{1,num} hr" : "{1,num} hrs", left))
                : (Loc.Tr("Imprisoned"), Loc.Tr("Waiting to be released")));
            return rows;
        }

        AddBountyFooter(rows, bounties, everyExpiry);
        return rows;
    }

    /// <summary>
    /// Keep wanted and expiry information even after a payout, without promising another reward.
    /// </summary>
    static void AddBountyFooter(List<(string, string)> rows, IReadOnlyList<BountyLine> bounties, bool everyExpiry)
    {
        rows.Add(("-------------------------", ""));
        if (bounties.All(b => b.Claim == BountyClaim.None))
            rows.Add((Loc.Tr("This character is wanted by the authorities. Turn them in for a reward."), ""));

        // The original appends the expiry to the turn-in line after a line break; a row of its own here, so its colour tag leads it.
        if (bounties.FirstOrDefault(v => v.Local) is { Amount: > 0 } local)
        {
            // The Meitou UI's per-faction expiry has no row for the null key, so a local null-key bounty takes it here.
            if (!everyExpiry || local.FactionIndex == BountyLedger.NoFaction) rows.Add((BountyExpiry(local), ""));
        }
        else rows.Add((MainTag + Loc.Tr("This character is not wanted by the local faction"), ""));
    }

    /// <summary>
    /// FUN_1405d1110: int(lifetime - elapsed) hours, "Notorious" in Title above 9999 (the lifetime is then 9999999).
    /// </summary>
    static string BountyExpiry(BountyLine bounty)
    {
        if (double.IsPositiveInfinity(bounty.HoursLeft))
            return TitleTag + Loc.Tr("Notorious: The bounty will never expire.");

        int hours = (int)bounty.HoursLeft;
        return MainTag + Loc.Tr(hours == 1 ? "The bounty will expire in {1,num} hr" : "The bounty will expire in {1,num} hrs", hours);
    }

    /// <summary>
    /// The payout goes to the whole faction. A save without the recipient cannot distinguish who collected it.
    /// </summary>
    static string ClaimNotice(BountyClaim claim) => claim switch
    {
        BountyClaim.OtherFaction => Loc.Tr("Another player has already claimed this bounty."),
        BountyClaim.OwnFaction => Loc.Tr("Your faction has already claimed this bounty."),
        _ => Loc.Tr("This bounty has already been claimed.")
    };

    /// <summary>
    /// Whether the bounty panel shows for the one selected character (<c>MainBarGUI</c> <c>FUN_1407211b0</c>, <b>Verified</b>): a bounty, a slave
    /// state, a status line (campaign leader, Diplomatic Status, a pending crime, the escaped flag) or the kidnap victim flag, carried or not.
    /// </summary>
    internal static bool ShowsBountyPanel(CharacterSnapshot lead) =>
        lead.Bounties.Count > 0 || lead.Slave is not null || lead.Status is not null || lead.KidnapVictim;

    /// <summary>
    /// The bounty panel's own text (the other output of <c>FUN_1405d2da0</c>): wanted by the local faction, Title <c>Bounty:</c> and its amount in
    /// Main; else both Greyed with the largest bounty (<c>FUN_140853740</c>).
    /// </summary>
    internal static PlayerInterface.HudLine BountyLine(IReadOnlyList<BountyLine> bounties)
    {
        var shown = bounties.FirstOrDefault(v => v.Local);
        if (shown.Amount <= 0 && bounties.Count > 0) shown = bounties.MaxBy(v => v.Amount);

        bool claimed = shown.Claim != BountyClaim.None;
        string label = claimed ? Loc.Tr("Claimed") : Loc.Tr("Bounty:");
        string amount = Loc.Tr("c.{1,num}", shown.Amount);
        string labelColour = shown.Local ? PlayerInterface.TitleColour : PlayerInterface.GreyColour;
        string valueColour = shown.Local && !claimed ? PlayerInterface.MainColour : PlayerInterface.GreyColour;

        return new(label, amount, labelColour, valueColour) { StrikeValue = claimed };
    }

    /// <summary>
    /// The status lines of a slave (<c>FUN_1405d4260</c>, <b>Observed</b>; docs/game/ui-screens.md section 4): a title, "Slave" (state 1), "Escaped
    /// slave" (state 2) or "Ex-slave" (state 3), and its text naming the owner ("someone" without one); a player character's text ends with the hint
    /// on the obedient-slave job (state 1) or on keeping the looks-like-a-slave level low (states 2 and 3); states 2 and 3 have the lie-low rows
    /// between them (<see cref="LieLowRows"/>). Engine choices: the hint is shown for player characters, the title takes the Title colour and the
    /// text the Main one.
    /// </summary>
    static List<(string Key, string Value)> SlaveRows(SlaveView slave, bool player)
    {
        string owner = slave.Owner.Length > 0 ? slave.Owner : Loc.Tr("someone");
        string text = slave.State switch
        {
            2 => Loc.Tr("A slave of {1} that has been seen escaping. Needs to lay low for a day and avoid getting spotted. {2}", owner,
                player ? EscapedHint() : ""),
            3 => Loc.Tr("Was once a slave of {1} but has now escaped. "
                + "The heat has died down but he still needs to avoid getting found out. {2}", owner, player ? ExSlaveHint() : ""),
            _ => Loc.Tr("A slave belonging to {1}. Not considered a person with rights, "
                + "a slave works for his master until death and nothing more. {2}", owner, player ? SlaveHint() : ""),
        };
        return [(TitleTag + SlaveTitle(slave.State), ""), .. LieLowRows(slave), (MainTag + text.TrimEnd(), "")];
    }

    /// <summary>
    /// An escaped slave's or ex-slave's rows (<c>FUN_1405d4260</c>, <b>Observed</b> by decompile; docs/game/ui-screens.md section 4), each label in
    /// Main after a <c>-</c>: Situation (Undiscovered in Good, else SEEN! in Bad while the recently-wanted marker runs), Looks like a slave (the
    /// level x 100 as a float, Main) and Time remaining (the whole hours left to lie low, Main); none for a slave.
    /// </summary>
    static List<(string Key, string Value)> LieLowRows(SlaveView slave)
    {
        if (slave.State <= 1) return [];

        string situation = slave.Seen
            ? ProductionWindows.BadTag + Loc.Tr("Seen!").ToUpperInvariant()
            : ProductionWindows.GoodTag + Loc.Tr("Undiscovered");
        string looks = MainTag + Loc.Format("{1,num,p=6}%", slave.Looks * 100);
        string left = MainTag + Loc.Plural("{1,num} hour", "{1,num} hours", slave.HoursLeft, slave.HoursLeft);
        return
        [
            (LieLowLabel(Loc.Tr("Situation:")), situation),
            (LieLowLabel(Loc.Tr("Looks like a slave:")), looks),
            (LieLowLabel(Loc.Tr("Time remaining:")), left),
        ];
    }

    /// <summary>
    /// A lie-low row's label: Main, a <c>-</c>, then the game's word.
    /// </summary>
    static string LieLowLabel(string label) => MainTag + "-" + label;

    /// <summary>
    /// The slave title of <paramref name="state"/>: escaped (2), ex-slave (3), else slave.
    /// </summary>
    static string SlaveTitle(int state) => Loc.Tr(state switch { 2 => "Escaped slave", 3 => "Ex-slave", _ => "Slave" });

    /// <summary>
    /// The player slave's hint: the Obedient slave job.
    /// </summary>
    static string SlaveHint() =>
        Loc.Tr("Your character will have a permanent job assigned called [Obedient slave]. While this is active he will automatically work for his "
            + "master. You can remove this job, but beware of the consequences...");

    /// <summary>
    /// The escaped slave's hint.
    /// </summary>
    static string EscapedHint() =>
        Loc.Tr("Keep your [Looks Like A Slave] level as low as possible, wear clothing or disguises and find a plastic surgeon to restore your hair. "
            + "Don't get spotted.");

    /// <summary>
    /// The ex-slave's hint.
    /// </summary>
    static string ExSlaveHint() =>
        Loc.Tr("Keep your [Looks Like A Slave] level as low as possible, wear clothing or disguises and find a plastic surgeon to restore your hair. "
            + "You should be safe if you stay out of towns.");

    /// <summary>
    /// The bounty panel's line for a status (<c>FUN_1405d4260</c>, <b>Observed</b>): its title in the Title colour (a pending crime's with its timer
    /// as the value), a slave's "Slave", "Escaped slave" or "Ex-slave"; null for a character with only a bounty (the Bounty line).
    /// </summary>
    internal static PlayerInterface.HudLine? StatusLine(CharacterSnapshot lead) => lead.Status switch
    {
        { Kind: StatusKind.Leader } => new(Loc.Tr("Leader"), "", PlayerInterface.TitleColour),
        { Kind: StatusKind.WarLeader } => new(Loc.Tr("War Leader"), "", PlayerInterface.TitleColour),
        { Kind: StatusKind.Kidnapped } => new(Loc.Tr("Kidnapped"), "", PlayerInterface.TitleColour),
        { Kind: StatusKind.Crime } crime => new(Loc.Tr("Committing Crime!"), Loc.Tr("{1,num}", crime.Timer), PlayerInterface.TitleColour,
            PlayerInterface.TitleColour),
        { Kind: StatusKind.EscapedPrisoner } => new(Loc.Tr("Escaped Prisoner"), "", PlayerInterface.TitleColour),
        { Kind: StatusKind.Diplomatic } => new(Loc.Tr("Diplomatic Status"), "", PlayerInterface.TitleColour),
        _ => lead.Slave is { } slave ? new(SlaveTitle(slave.State), "", PlayerInterface.TitleColour) : null,
    };

    /// <summary>
    /// A status line's tooltip text (<c>FUN_1405d4260</c>, <b>Observed</b>): a pending crime timed above 3 was caught ("... Current bounty is c.N"
    /// with a local bounty), else it is still unseen; an escaped prisoner's expiry is the exe's constant 99999 hours.
    /// </summary>
    static List<(string Key, string Value)> StatusRows(StatusView status)
    {
        string text = status.Kind switch
        {
            StatusKind.Leader => Loc.Tr("This is the leader of this group."),
            StatusKind.WarLeader => Loc.Tr("This is the Commander in charge of an entire army."),
            StatusKind.Kidnapped => Loc.Tr("This character has been kidnapped, law enforcers will try to help"),
            StatusKind.EscapedPrisoner => Loc.Tr("This character broke out of prison, if he gets spotted by any guards he is in trouble. "
                + "Leave town to clear this status. Expires in {1}",
                Loc.Tr(EscapedExpiry == 1 ? "{1,num} hr" : "{1,num} hrs", EscapedExpiry)),
            StatusKind.Diplomatic => Loc.Tr("This is a special person with diplomatic importance. Anyone who attacks this guy will be in serious "
                + "trouble with his faction."),
            _ when status.Timer <= 3 => Loc.Tr("This character is currently committing {1}, make sure nobody witnesses it.", Loc.Tr(status.Crime)),
            _ when status.Bounty < 1 => Loc.Tr("This character has been caught committing {1}! "
                + "He might end up with a bounty on his head if he can't vanish.", Loc.Tr(status.Crime)),
            _ => Loc.Tr("This character has been caught committing {1}! He might end up with a bounty on his head if he can't vanish. "
                + "Current bounty is c.{2,num}", Loc.Tr(status.Crime), status.Bounty),
        };
        return [(MainTag + text, "")];
    }

    /// <summary>
    /// The hours the escaped-prisoner text names: the exe passes a constant (<c>FUN_1405d4260</c>, <b>Observed</b>).
    /// </summary>
    const int EscapedExpiry = 99999;

    /// <summary>
    /// Gives the HUD's widgets their tooltips (user strings through the bindings, which the arranged controls merge) and the selected building's
    /// status word its own.
    /// </summary>
    internal void BindTooltips(UiBindings b)
    {
        void Add(string name, string text)
        {
            var tip = UiTooltips.TextProperties(text, "fixed");
            b.Properties[name] = b.Properties.TryGetValue(name, out var existing) ? Merged(existing, tip) : tip;
        }

        BindHudTips(b);

        if (player.Lead() is { } wanted && BountyPanelRows(wanted) is { } rows)
        {
            var tip = UiTooltips.RowProperties(rows, "fixed");
            foreach (string name in BountyWidgets) b.Properties[name] = b.Properties.TryGetValue(name, out var existing) ? Merged(existing, tip) : tip;
        }
        else if (player.Lead() is { } other && player.ModOwnStatus(other) is { Tooltip: { } modTip })
        {
            foreach (string name in BountyWidgets) Add(name, modTip);
        }

        if (player.BuildingSelection.BuildingFocus() is { } focus)
        {
            var (_, _, _, status, _, _) = player.BuildingSelection.BuildingLines(focus);
            if (BuildingStatusTip(status, player.BuildingSelection.PanelMachine(focus)) is { } tip) Add("HealthText", tip);
        }
        else if (player.Lead() is { Body: not null } lead) Add("HealthText", HudPanels.HealthWord(lead, player.FixDyingLabel).Tip);
    }

    /// <summary>
    /// The bounty panel's tooltip rows for the selected character (status or slave rows, each faction's bounty rows, then the code mods' values
    /// beside the status, <see cref="CharacterPanelHooks.ValueRows"/>), shared by the classic HUD's <c>BountyPanel</c> widgets and the Meitou
    /// inspector's badge; null when the panel does not show (<see cref="ShowsBountyPanel"/>).
    /// </summary>
    internal List<(string Key, string Value)>? BountyPanelRows(CharacterSnapshot wanted)
    {
        if (!ShowsBountyPanel(wanted)) return null;

        var rows = wanted.Status is { } status ? StatusRows(status) : wanted.Slave is { } slave ? SlaveRows(slave, wanted.IsPlayer) : [];

        // The original leader, kidnapped and diplomat entries list no bounty rows (FUN_1405d4260, Verified: docs/game/ui-screens.md section 4).
        // Multiplayer still needs the notice for a paid reward alongside those statuses.
        var bare = wanted.Status is { Kind: StatusKind.Leader or StatusKind.WarLeader or StatusKind.Kidnapped or StatusKind.Diplomatic };
        if (wanted.Bounties.Count > 0)
            rows.AddRange(BountyRows(wanted.Bounties, wanted.Prison, player.UiMode == UiMode.Meitou, bare));

        if (player.ModStatusValues(wanted) is { Count: > 0 } modValues)
            rows.AddRange(CharacterPanelHooks.ValueRows(modValues));

        return rows;
    }

    /// <summary>
    /// The HUD widgets' fixed tooltips (<see cref="HudTips"/>) over what the widgets already bind.
    /// </summary>
    static void BindHudTips(UiBindings b)
    {
        foreach (var (widget, tip) in HudTipProperties)
            b.Properties[widget] = b.Properties.TryGetValue(widget, out var existing) ? Merged(existing, tip) : tip;
    }

    /// <summary>
    /// A copy of <paramref name="existing"/> with <paramref name="tip"/>'s user strings set over it, sized for both.
    /// </summary>
    static Dictionary<string, string> Merged(IReadOnlyDictionary<string, string> existing, Dictionary<string, string> tip)
    {
        var properties = new Dictionary<string, string>(existing.Count + tip.Count);
        foreach (var (key, value) in existing) properties[key] = value;
        foreach (var (key, value) in tip) properties[key] = value;

        return properties;
    }

    #endregion

    #region Item tooltips

    // ---- item tooltips (the Item classes' vfunc_79: FUN_1407ae130 and its callees) ----

    /// <summary>
    /// What an item cell's tooltip shows: the item as the inventory or the trade window lists it.
    /// </summary>
    internal sealed record ItemTip(string Record, string Material, string Name, int Quantity, float Weight, float Quality, string Company, int Level,
        float Charges, float MaxCharges, int StolenFrom, TradeItemView? Trade, string? MapNote)
    {
        /// <summary>
        /// Only the name (a cell given no tip).
        /// </summary>
        public bool Brief { get; init; }

        /// <summary>
        /// The customer's own item while trading (its Sell value is the transfer's price); otherwise a stock item's Value is.
        /// </summary>
        public bool Goods { get; init; }

        /// <summary>
        /// The smith who crafted the item ("" none); its tooltip ends with the crafted-by block.
        /// </summary>
        public string Crafter { get; init; } = "";

        /// <summary>
        /// The clan of the smith as stamped in a multiplayer game (<see cref="InventoryItemView.CrafterClan"/>; "" not stamped: the viewer's faction).
        /// </summary>
        public string CrafterClan { get; init; } = "";

        /// <summary>
        /// That clan's players as stamped (<see cref="InventoryItemView.CrafterPlayers"/>; "" not stamped): a line under the crafted-by heading.
        /// </summary>
        public string CrafterPlayers { get; init; } = "";

        /// <summary>
        /// The item's <c>unique</c> flag: the [Unique] marker row of a general item.
        /// </summary>
        public bool Unique { get; init; }

        /// <summary>
        /// How many items a bag holds (-1: not a bag): an empty one is named "{name} (empty)".
        /// </summary>
        public int BagItems { get; init; } = -1;

        /// <summary>
        /// The item's code-mod marks as stored (<see cref="InventoryItemView.Tags"/>; "" none), for the mods' tooltip lines and shown names.
        /// </summary>
        public string Tags { get; init; } = "";

        /// <summary>
        /// Who holds the item and its index there (<see cref="InventoryItemView.Index"/>; -1 with no holder), for the mods' tooltip lines
        /// (<see cref="UiItemTooltipContext.Owner"/>); null for an item no command can name (a trader's stock, a debug window's).
        /// </summary>
        public Simulation.Items.ItemOwner? Owner { get; init; }

        /// <summary>
        /// The item's index in <see cref="Owner"/>'s items; -1 without an owner.
        /// </summary>
        public int Index { get; init; } = -1;

        /// <summary>
        /// The chance a take of the item goes unseen, for another faction's item its window's opener would steal
        /// (<see cref="InventoryItemView.StealChance"/>); null otherwise.
        /// </summary>
        public float? StealChance { get; init; }

        /// <summary>
        /// The name of the character a stolen item was taken from ("": gone from the world, null: the mark names no character;
        /// <see cref="InventoryItemView.StolenOwner"/>).
        /// </summary>
        public string? StolenOwner { get; init; }

        /// <summary>
        /// The faction whose uniform the piece is (<see cref="InventoryItemView.Uniform"/>, the faction record id; "" none).
        /// </summary>
        public string Uniform { get; init; } = "";

        /// <summary>
        /// The item's own lock (shackles; <see cref="InventoryItemView.Lock"/>): its tooltip's State and Strength rows and its description's
        /// sentence. Null for an item without one.
        /// </summary>
        public Simulation.Items.ItemLockView? Lock { get; init; }

        /// <summary>
        /// The item's footprint width in inventory cells as it lies (<see cref="InventoryItemView.Width"/>).
        /// </summary>
        public int Width { get; init; }

        /// <summary>
        /// The item's footprint height in inventory cells as it lies (<see cref="InventoryItemView.Height"/>).
        /// </summary>
        public int Height { get; init; }

        /// <summary>
        /// The item lies turned a quarter (<see cref="InventoryItemView.Rotated"/>): <see cref="Width"/> and <see cref="Height"/> are the turned
        /// footprint's. Comparison turns a weapon upright, as equip does.
        /// </summary>
        public bool Rotated { get; init; }

        /// <summary>
        /// The section of its holder's inventory the item lies in (<see cref="InventoryItemView.Section"/>; "" a trader's stock), which tells
        /// worn gear from carried.
        /// </summary>
        public string Section { get; init; } = "";

        /// <summary>
        /// The item's <c>color sid</c> (<see cref="InventoryItemView.Colour"/>; "" none).
        /// </summary>
        public string Colour { get; init; } = "";

        /// <summary>
        /// A tooltip of the name only (<see cref="Brief"/>).
        /// </summary>
        public static ItemTip NameOnly(string record, string material, string name, int quantity) =>
            new(record, material, name, quantity, 0, 0, "", 0, 0, 0, -1, null, null) { Brief = true };

        /// <summary>
        /// The tooltip of an inventory item; with <paramref name="trade"/> a customer's own item in a trade.
        /// </summary>
        public static ItemTip Of(InventoryItemView v, TradeItemView? trade = null, string? mapNote = null) =>
            new(v.Record, v.Material, v.Name, v.Quantity, v.Weight, v.Quality, v.Company, v.Level, v.Charges, v.MaxCharges, v.StolenFrom, trade,
                mapNote)
            {
                Goods = trade is not null,
                Crafter = v.Crafter,
                CrafterClan = v.CrafterClan,
                CrafterPlayers = v.CrafterPlayers,
                Unique = v.Unique,
                BagItems = v.BagItems,
                StealChance = v.StealChance,
                StolenOwner = v.StolenOwner,
                Uniform = v.Uniform,
                Tags = v.Tags,
                Lock = v.Lock,
                Width = v.Width,
                Height = v.Height,
                Rotated = v.Rotated,
                Section = v.Section,
                Colour = v.Colour,
            };

        /// <summary>
        /// The tooltip of a trader's stock item.
        /// </summary>
        public static ItemTip Of(TradeItemView v) =>
            new(v.Record, v.Material, v.Name, v.Quantity, v.Weight, v.Quality, v.Company, v.Level, v.Charges, v.MaxCharges, v.StolenFrom, v, null)
            {
                Tags = v.Tags,
                Unique = v.Unique,
                BagItems = v.BagItems,
                StolenOwner = v.StolenOwner,
                Uniform = v.Uniform,
                Lock = v.Lock,
                Width = v.Width,
                Height = v.Height,
                Rotated = v.Rotated,
            };
    }

    /// <summary>
    /// <paramref name="v"/> with at most one decimal.
    /// </summary>
    static string Number(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>
    /// A weather kind's name in item tooltips (<c>FUN_140796480</c>).
    /// </summary>
    static string WeatherKindName(Meitou.Data.World.WeatherAffecting kind) => kind switch
    {
        Data.World.WeatherAffecting.DustStorm => "Duststorms",
        Data.World.WeatherAffecting.Acid => "Acid",
        Data.World.WeatherAffecting.Burning => "Burning",
        Data.World.WeatherAffecting.Gas => "Gas",
        Data.World.WeatherAffecting.Rain => "Rain",
        _ => "None",
    };

    /// <summary>
    /// A prosthetic's rows (<c>FUN_1407a9080</c>, <b>Verified</b> in the decompile): the grade of its level in the grade colour, <c>-Max HP</c>, the
    /// <c>-----STATS-----</c> header, a row per stat whose multiplier at that level is not 1
    /// (<see cref="Meitou.Data.Gameplay.Bodies.LimbReplacement.Multiplier"/>) as int((m - 1) x 100) percent with its sign, a bonus in the good colour
    /// and a penalty in the bad one, <c>-Unarmed damage bonus</c> when not 0, and a rule (the weight follows).
    /// </summary>
    static IEnumerable<TooltipLine> LimbRows(LimbReplacement limb, int level)
    {
        int grade = ArmourTooltip.GradeOf(level);
        yield return new(Loc.Tr("{1} Grade", Loc.Tr(ArmourTooltip.GradeNames[grade])), "", GradeTone(grade));
        float t = level * 0.01f;
        float hp = MathF.Floor(limb.Hp(t));
        yield return new TooltipLine("-Max HP", Number(hp), TooltipTone.Title, TooltipTone.Ink) { Amount = TooltipAmount.One(hp, 0) };
        yield return new("-----STATS-----", "", TooltipTone.Grey);

        foreach (var stat in Enum.GetValues<StatsEnumerated>())
        {
            float m = limb.Multiplier(stat, t);
            if (m == 1) continue;

            int percent = (int)((m - 1) * 100);
            yield return new TooltipLine("-" + StatsWindow.StatLabel(stat),
                (percent >= 1 ? "+" : "") + percent.ToString(CultureInfo.InvariantCulture) + "%",
                TooltipTone.Title, m < 1 ? TooltipTone.Bad : TooltipTone.Good)
            {
                Amount = TooltipAmount.One(percent, 0, "%"),
            };
        }

        if (limb.UnarmedDamageBonus(t) is not 0 and var unarmed)
        {
            yield return new TooltipLine("-Unarmed damage bonus", unarmed.ToString(CultureInfo.InvariantCulture), TooltipTone.Title,
                unarmed < 0 ? TooltipTone.Bad : TooltipTone.Good)
            {
                Amount = TooltipAmount.One(unarmed, 0),
            };
        }

        yield return new("----------------", "", TooltipTone.Grey);
    }

    /// <summary>
    /// A backpack's rows after its prices (<c>FUN_1407aa090</c>, <b>Verified</b> in the decompile): a 12-dash rule, <c>-Encumbrance reduction</c>
    /// (Good) as int((1 - <c>encumbrance effect</c>) x 100)% (Title), <c>-Combat skills bonus</c> when not 0 (Bad, or Good with a plus), then
    /// <c>-Athletics effect</c>, <c>-Combat speed effect</c>, <c>-Stealth skill effect</c> and <c>-Dodge skill effect</c> (both the <c>stealth
    /// mult</c>) as <c>0.00x</c>, Bad below 1, Good above, Main at 1.
    /// </summary>
    static IEnumerable<TooltipLine> ContainerRows(GameRecord pack)
    {
        yield return new("------------");
        float encumbrance = MathF.Max(pack.GetFloat("encumbrance effect", 1), 0);
        int reduction = (int)((1 - encumbrance) * 100);
        yield return new TooltipLine("-Encumbrance reduction", reduction.ToString(CultureInfo.InvariantCulture) + "%", TooltipTone.Good,
            TooltipTone.Title)
        {
            Amount = TooltipAmount.One(reduction, 0, "%"),
        };

        int bonus = pack.GetInt("combat skill bonus", 0);

        if (bonus != 0)
        {
            string text = (bonus > 0 ? "+" : "") + bonus.ToString(CultureInfo.InvariantCulture);
            yield return new TooltipLine("-Combat skills bonus", text, TooltipTone.Ink, bonus > 0 ? TooltipTone.Good : TooltipTone.Bad)
            {
                Amount = TooltipAmount.One(bonus, 0),
            };
        }

        // A negative stealth mult reads as 1 (FUN_140763810); zero stays.
        float stealth = pack.GetFloat("stealth mult", 1);
        if (stealth < 0) stealth = 1;

        yield return Effect("-Athletics effect", pack.GetFloat("athletics mult", 1));
        yield return Effect("-Combat speed effect", pack.GetFloat("combat speed mult", 1));
        yield return Effect("-Stealth skill effect", stealth);
        yield return Effect("-Dodge skill effect", stealth);

        static TooltipLine Effect(string label, float factor)
        {
            var tone = factor < 1 ? TooltipTone.Bad : factor > 1 ? TooltipTone.Good : TooltipTone.Main;
            return new TooltipLine(label, factor.ToString("0.00", CultureInfo.InvariantCulture) + "x", TooltipTone.Main, tone)
            {
                Amount = TooltipAmount.One(factor, 2, "x"),
            };
        }
    }

    /// <summary>
    /// A blueprint's state and Tech Level rows (<c>FUN_1407ab430</c>, <b>Observed</b> by decompile): finished before, "Research already known"
    /// (Title); a research <c>level</c> above the bench level (<c>uses_level</c>), "Needs research bench level {1,num}" (BadBright); requirements
    /// met, "Right-click to learn tech" (Title), else "Cannot learn this yet" (BadBright). Then <c>Tech Level</c> (ink) with the level (Main).
    /// </summary>
    IEnumerable<TooltipLine> BlueprintRows(GameRecord research)
    {
        var state = player.Session.CurrentSnapshot.Research;
        int level = research.GetInt("level");
        yield return state.Known.Contains(research.StringId) ? new(Loc.Tr("Research already known"), "", TooltipTone.Title)
            : level > state.BenchLevel ? new(Loc.Tr("Needs research bench level {1,num}", level), "", TooltipTone.BadBright)
            : state.RequirementsMet.Contains(research.StringId) ? new(Loc.Tr("Right-click to learn tech"), "", TooltipTone.Title)
            : new(Loc.Tr("Cannot learn this yet"), "", TooltipTone.BadBright);
        yield return new(Loc.Tr("Tech Level"), level.ToString(CultureInfo.InvariantCulture), TooltipTone.Ink, TooltipTone.Main);
    }

    /// <summary>
    /// A blueprint's requirement and unlock rows after the prices (<c>FUN_1407ab430</c>, <c>FUN_14079a890</c>, <b>Observed</b>): <c>Requirements:</c>
    /// with each <c>requirements</c> record's name, cyan when finished and BadBright when not (the original packs the first into one row and the
    /// rest, ", "-joined, into a second; Meitou gives each its own row, one tone per value), then a row per <c>enable buildings</c>, <c>enable weapon
    /// type</c>, <c>enable weapon model</c>, <c>enable armour</c> and <c>enable item</c> reference with the name in Good, leaving out the
    /// buildings Meitou added that the world's switches hold back (<see cref="Data.Gameplay.Construction.BuiltInBuildings.HiddenUnlock"/>).
    /// </summary>
    IEnumerable<TooltipLine> UnlockRows(GameRecord research)
    {
        var known = player.Session.CurrentSnapshot.Research.Known;
        var rules = player.Session.CurrentSnapshot.Rules;
        var db = player.GameDb?.Invoke();
        bool first = true;

        foreach (var req in research.GetReferences("requirements"))
        {
            if (player.RecordName?.Invoke(req.TargetStringId) is not { Length: > 0 } name) continue;

            bool done = known.Contains(req.TargetStringId) || player.Session.CurrentSnapshot.UnlockedBuildings.Contains(req.TargetStringId);
            yield return new(first ? Loc.Tr("Requirements:") : "", name, TooltipTone.Default, done ? TooltipTone.Cyan : TooltipTone.BadBright);
            first = false;
        }

        foreach (var (field, label) in UnlockFields)
        {
            foreach (var r in research.GetReferences(field))
            {
                bool hidden = db is not null
                    && Data.Gameplay.Construction.BuiltInBuildings.HiddenUnlock(db, field, r.TargetStringId, rules.CopperDrills, rules.StockBuildings);
                if (hidden) continue;

                if (player.RecordName?.Invoke(r.TargetStringId) is { Length: > 0 } name)
                    yield return new(Loc.Tr(label), name, TooltipTone.Default, TooltipTone.Good);
            }
        }
    }

    /// <summary>
    /// The unlock reference fields of a RESEARCH record in tooltip display order, paired with their row labels.
    /// </summary>
    static readonly (string Field, string Label)[] UnlockFields =
    [
        ("enable buildings", "New Building:"),
        ("enable weapon type", "New Weapon Class:"),
        ("enable weapon model", "New Weapons Grade:"),
        ("enable armour", "New Armour Type:"),
        ("enable item", "New Items:"),
    ];

    /// <summary>
    /// The snapshot research tree reference last indexed into <see cref="_treeUnlocks"/>.
    /// </summary>
    IReadOnlyList<Simulation.Production.ResearchTreeNode>? _cachedTree;

    /// <summary>
    /// Cached unlock previews by research record id, built from <see cref="_cachedTree"/>.
    /// </summary>
    readonly Dictionary<string, IReadOnlyList<Simulation.Production.ResearchUnlockPreview>> _treeUnlocks = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the unlock previews for the blueprint item cell registered under <paramref name="itemKey"/> (empty when not a blueprint or when
    /// it unlocks nothing shown).
    /// </summary>
    internal IReadOnlyList<Simulation.Production.ResearchUnlockPreview> ItemUnlockPreviews(string itemKey)
    {
        if (!ItemTips.TryGetValue(itemKey, out var tip) || tip.Company.Length == 0) return [];
        if (ItemRecordOf?.Invoke(tip.Company) is not { Type: Data.Fcs.FcsRecordType.Research } research) return [];

        var tree = player.Session.CurrentSnapshot.Research.Tree;
        if (!ReferenceEquals(tree, _cachedTree))
        {
            _treeUnlocks.Clear();
            for (int i = 0; i < tree.Count; i++) _treeUnlocks[tree[i].Id] = tree[i].UnlockPreviews;
            _cachedTree = tree;
        }

        if (_treeUnlocks.TryGetValue(research.StringId, out var cached) && cached.Count > 0) return cached;

        var rules = player.Session.CurrentSnapshot.Rules;
        var db = player.GameDb?.Invoke();
        List<Simulation.Production.ResearchUnlockPreview>? fallback = null;
        foreach (var (field, _) in UnlockFields)
        {
            foreach (var r in research.GetReferences(field))
            {
                bool hidden = db is not null
                    && Data.Gameplay.Construction.BuiltInBuildings.HiddenUnlock(db, field, r.TargetStringId, rules.CopperDrills, rules.StockBuildings);
                if (hidden) continue;

                if (player.RecordName?.Invoke(r.TargetStringId) is not { Length: > 0 } name) continue;
                (fallback ??= []).Add(new(field, name, null, r.TargetStringId));
            }
        }

        return fallback is not null ? fallback : [];
    }

    /// <summary>
    /// The rows of an item's tooltip, in the order the item classes write them (<b>Observed</b>, decompile of <c>FUN_1407ae130</c>, the weapon and
    /// armour functions): the name (with the stack count), kind markers, the stolen mark, the class's own rows, the weight, then the prices while
    /// trading, the charges and the quality. A row's label carries a leading hyphen as the original's do (docs/game/ui-screens.md "Tooltips"). What
    /// Meitou has no data for is left out (listed there). <paramref name="mods"/> false leaves the code mods' lines off (the worn comparison panel).
    /// </summary>
    internal List<TooltipLine> ItemLines(ItemTip t, bool mods = true)
    {
        var record = ItemRecordOf?.Invoke(t.Record);
        var type = record?.Type;

        // A weapon's grade is its model ("Mk I"), shown under the name in the colour of its level's grade; a brief tooltip puts it before the name
        // ("Mk I Fragment Axe").
        string? model = type == Data.Fcs.FcsRecordType.Weapon && t.Material.Length > 0 && player.RecordName?.Invoke(t.Material) is { Length: > 0 } m
            ? m
            : null;

        // A blueprint is titled with its research (BlueprintItem's first tooltip function, FUN_1407ab430): the name, "Research Blueprint", its state
        // and Tech Level (BlueprintRows); the requirement and unlock rows follow the prices.
        var research = ItemRecordOf?.Invoke(t.Company) is { Type: Data.Fcs.FcsRecordType.Research } r ? r : null;
        string itemName = player.ShownItemName(t.Record, t.Name, t.Tags);
        string name = research?.ShownName() ?? (t.Brief && model is not null ? model + " " + itemName : itemName);

        // An empty bag: " (" + "empty" + ")" after its name (FUN_1407aa090).
        if (!t.Brief && t.BagItems == 0) name += " (" + Loc.Tr("empty") + ")";

        var lines = new List<TooltipLine> { new(t.Quantity > 1 ? $"{name} ({t.Quantity})" : name, "", TooltipTone.Title) };
        if (!t.Brief && type == Data.Fcs.FcsRecordType.Armour && UniformRow(t) is { } uniform) lines.Add(uniform);
        if (t.Trade is { Buyback: true } trade) lines.Add(new(BuybackRow(trade, t.Quantity), ""));
        if (t.Brief) return lines;

        AddGradeRows(lines, t, type, model, research);

        var combat = CombatOf?.Invoke();
        var armour = type == Data.Fcs.FcsRecordType.Armour ? combat?.Armour(t.Record) : null;
        var armourLines = armour is not null ? ArmourTooltip.Head(armour, t.Level) : null;
        var armourHead = armourLines?.Select(ArmourRow).ToList();
        var limbRows = type == Data.Fcs.FcsRecordType.LimbReplacement ? LimbRows(LimbReplacement.From(record!), t.Level).ToList() : null;

        // The grade line sits under the name; the rest of the head goes above the weight.
        if (armourLines is [{ Kind: ArmourTooltip.LineKind.Grade }, ..])
        {
            lines.Add(armourHead![0]);
            armourHead.RemoveAt(0);
        }

        if (limbRows is not null)
        {
            lines.Add(limbRows[0]);
            limbRows.RemoveAt(0);
        }

        int function = type == Data.Fcs.FcsRecordType.Item ? record!.GetInt("item function") : 0;

        // A bag's own weight, without its contents (Item +0x120, FUN_1407aa090).
        float unitWeight = type == Data.Fcs.FcsRecordType.Container ? record!.GetFloat("weight kg")
            : t.Quantity > 0 ? t.Weight / t.Quantity
            : t.Weight;

        // The original prints Unique in the general item class's function alone (FUN_1407ae130, its one use); the classes with a function of their
        // own (weapon, armour, crossbow, prosthetic, bag, blueprint) never say it, though their items can hold the flag.
        bool ownTooltip = research is not null || type is Data.Fcs.FcsRecordType.Weapon or Data.Fcs.FcsRecordType.Armour
            or Data.Fcs.FcsRecordType.Crossbow or Data.Fcs.FcsRecordType.LimbReplacement or Data.Fcs.FcsRecordType.Container;
        AddKindMarkers(lines, t, record, function, showUnique: t.Unique && !ownTooltip);
        AddStolenRows(lines, t);
        AddAmmunitionRows(lines, t, function);

        if (type == Data.Fcs.FcsRecordType.Crossbow && combat?.Crossbow(t.Record) is { } bow) AddCrossbowRows(lines, t, bow, combat, unitWeight);
        else if (type == Data.Fcs.FcsRecordType.Weapon && combat?.Weapon(t.Record) is { } weapon) AddWeaponRows(lines, t, weapon, combat);
        else AddWeightRows(lines, t, type, armour, armourHead, limbRows, unitWeight);

        AddPriceRows(lines, t);

        if (type == Data.Fcs.FcsRecordType.Container) lines.AddRange(ContainerRows(record!));
        if (research is not null) lines.AddRange(UnlockRows(research));

        AddAveragePriceRows(lines, t, type);
        if (t.Lock is { } itemLock) AddLockRows(lines, record, itemLock);
        else if (armour is not null) AddArmourTail(lines, t, record, armour);
        AddChargeRows(lines, t, type, function);
        if (t.MapNote is not null || type == Data.Fcs.FcsRecordType.MapItem) AddMapNoteRows(lines, t);
        if (mods) AddModRows(lines, t);

        // The record's description closes every other item's tooltip, with no blank row before it (the second tooltip function, FUN_14079f4d0 and its
        // overrides).
        if (armour is null && t.Lock is null && record?.GetShownString("description") is { Length: > 0 } text)
            lines.Add(new(text, "", TooltipTone.Ink, Paragraph: true));
        if (type == Data.Fcs.FcsRecordType.Weapon) lines.AddRange(WeaponTail(t, model));
        AddRecordModsRow(lines, record);

        return lines;
    }

    /// <summary>
    /// Meitou's last row: a blank row, then the mods the item's record comes from (<see cref="RecordModsText"/>); none for a base-game record no
    /// mod changed.
    /// </summary>
    void AddRecordModsRow(List<TooltipLine> lines, GameRecord? record)
    {
        if (record is null || RecordModsLine?.Invoke(record) is not { Length: > 0 } mods) return;

        lines.Add(new(" "));
        lines.Add(new(mods, "", TooltipTone.GreyBright, Paragraph: true));
    }

    /// <summary>
    /// The code mods' lines for the item (<see cref="UiRegistration.AddItemTooltipLines"/>), each a label and an optional value: after the game's row
    /// a line names (<see cref="UiItemTooltipLine.After"/>), else after the game's rows.
    /// </summary>
    void AddModRows(List<TooltipLine> lines, ItemTip t)
    {
        bool first = !Equals(t, _modRowsShownFor);
        _modRowsShownFor = t;
        int game = lines.Count;
        var placed = new List<(int At, TooltipLine Line)>();
        foreach (var line in player.ModItemTooltipLines(t, first))
        {
            var row = new TooltipLine(line.Label, line.Value ?? "")
            {
                KeyColour = UiLineStyle.Ink(line.Style?.Label),
                ValueColour = UiLineStyle.Ink(line.Style?.Value),
            };
            int at = line.After is { } after && game > 0 ? lines.FindLastIndex(game - 1, game, l => GameRowIs(l, after)) : -1;
            if (at < 0) lines.Add(row);
            else placed.Add((at + 1, row));
        }

        // From the last place up, so the places above keep their index; lines at one place keep their order.
        foreach (var group in placed.GroupBy(p => p.At).OrderByDescending(g => g.Key))
            lines.InsertRange(group.Key, group.Select(p => p.Line));
    }

    /// <summary>
    /// Whether <paramref name="row"/> is the game's row labelled <paramref name="label"/> (its key without the leading <c>-</c> of a price row).
    /// </summary>
    static bool GameRowIs(TooltipLine row, string label) => row.Key.AsSpan().TrimStart('-').SequenceEqual(label);

    /// <summary>
    /// The item tooltip the mods' lines were last asked for: a tooltip built again for an equal tip (each frame it shows) is not a first showing
    /// (<see cref="UiItemTooltipContext.First"/>); another item's tooltip, or the item changed, is.
    /// </summary>
    ItemTip? _modRowsShownFor;

    /// <summary>
    /// The <c>Faction Uniform:</c> row of a faction's uniform piece, right under the name (<c>FUN_1407a1650</c>, <b>Verified</b> in the decompile):
    /// the label in Bad, the faction's name in Bad, or in Ink when it is the player faction's ally (<c>FUN_1406b2630</c>: the same faction or
    /// relation 50 and up). Null for no uniform or a faction the data lacks.
    /// </summary>
    TooltipLine? UniformRow(ItemTip t)
    {
        if (t.Uniform.Length == 0 || player.PopulationOf?.Invoke() is not { } d || d.FactionIndex(t.Uniform) is not (>= 0 and var faction))
            return null;

        int mine = player.Viewer.Faction;
        var tone = mine >= 0 && player.StandingTo(faction).Ally ? TooltipTone.Ink : TooltipTone.Bad;
        return new("Faction Uniform:", player.ShownFactionName(faction) ?? "", TooltipTone.Bad, tone);
    }

    /// <summary>
    /// The buy-back row (<c>FUN_1407a13a0</c>): <c>Buyback</c>, and after it <c> ({1,num})</c> with the buy-back units when the stack holds more
    /// units than that (the open trade's units joined a stack).
    /// </summary>
    static string BuybackRow(TradeItemView trade, int quantity) =>
        trade.BuybackUnits < quantity ? Loc.Tr("Buyback") + Loc.Tr(" ({1,num})", trade.BuybackUnits) : "Buyback";

    /// <summary>
    /// A blueprint's research title and rows, then the grade line right under the name (a weapon's model, a crossbow's grade).
    /// </summary>
    void AddGradeRows(List<TooltipLine> lines, ItemTip t, Data.Fcs.FcsRecordType? type, string? model, GameRecord? research)
    {
        if (research is not null)
        {
            lines.Add(new(Loc.Tr("Research Blueprint"), "", TooltipTone.Title));
            lines.AddRange(BlueprintRows(research));
        }

        // Every grade line (weapon model, armour, crossbow, prosthetic) goes right under the name, as in the original.
        if (model is not null) lines.Add(new(model, "", GradeTone(WeaponGrade(t.Level))));
        else if (type == Data.Fcs.FcsRecordType.Crossbow)
        {
            int grade = ArmourTooltip.GradeOf(t.Level);
            lines.Add(new(Loc.Tr("{1} Grade", Loc.Tr(ArmourTooltip.GradeNames[grade])), "", GradeTone(grade)));
        }
    }

    /// <summary>
    /// The kind markers, and a food's nutrition and ingredients.
    /// </summary>
    void AddKindMarkers(List<TooltipLine> lines, ItemTip t, GameRecord? record, int function, bool showUnique)
    {
        // The kind markers in the original's order (FUN_1407ae130): Ammunition, Research Artifact (the record's artifact flag), Unique (the item's
        // flag; both Special, #14ffdc), Book, Food.
        if (function == 16) lines.Add(new("[Ammunition]", "", TooltipTone.Main));
        if (record?.GetBool("artifact") == true) lines.Add(new("[Research Artifact]", "", TooltipTone.Cyan));
        if (showUnique) lines.Add(new("[Unique]", "", TooltipTone.Cyan));
        if (function == 13) lines.Add(new("[Book]", "", TooltipTone.Main));

        if (function is 3 or 15)
        {
            // Special food (15) skips the marker for "Possibly Edible" and the races it is for; both then share Nutrition (one unit's charges left,
            // truncated) and the record's ingredients by name (", "-joined, empty for raw food); no leading hyphen.
            if (function == 3) lines.Add(new("[Food]", "", TooltipTone.Good));
            else
            {
                lines.Add(new("Possibly Edible", "", TooltipTone.Good));
                if (SpecialFoodRaces?.Invoke(t.Record) is { Length: > 0 } eaters)
                    lines.Add(new("-" + Loc.Tr("Only for:"), eaters, TooltipTone.Title, TooltipTone.Title));
            }

            int nutrition = (int)t.Charges;
            lines.Add(new TooltipLine("Nutrition", nutrition.ToString(CultureInfo.InvariantCulture) + " nu", TooltipTone.Ink, TooltipTone.Ink)
            {
                Amount = TooltipAmount.One(nutrition, 0, "nu"),
            });
            var ingredients = string.Join(", ", record!.GetReferences("ingredients")
                .Select(r => player.RecordName?.Invoke(r.TargetStringId))
                .Where(n => n is { Length: > 0 }));
            lines.Add(new("Ingredients", ingredients, TooltipTone.Ink, TooltipTone.Ink));
        }
    }

    /// <summary>
    /// The stealing chance, trader's answer for contraband, fencing chance and owner.
    /// </summary>
    void AddStolenRows(List<TooltipLine> lines, ItemTip t)
    {
        // An item its window's opener would steal: the roll's chance (FUN_140712920 "Stealing chance:", Observed), shown as the fencing row.
        if (t.StealChance is { } steal)
        {
            int stealPercent = (int)(Math.Min(steal, 1) * 100);
            lines.Add(new TooltipLine("STEALING CHANCE:", stealPercent.ToString(CultureInfo.InvariantCulture) + "%", TooltipTone.Bad, TooltipTone.Bad)
            {
                Amount = TooltipAmount.One(stealPercent, 0, "%"),
            });
        }

        if (t.Goods && t.Trade is { Illegal: true } && player.Session.CurrentSnapshot.Trade is { } trade)
            lines.Add(TradeWindows.IllegalGoodsPrompt(trade));

        // A stolen good the open shop would roll on: its fencing chance above the owner, as the sale prompt shows it (Observed, the original's trade
        // tooltip; #330).
        if (t.Goods && t.Trade is { FenceChance: { } fence })
        {
            int fencePercent = (int)(fence * 100);
            lines.Add(new TooltipLine("FENCING CHANCE:", fencePercent.ToString(CultureInfo.InvariantCulture) + "%", TooltipTone.Bad, TooltipTone.Bad)
            {
                Amount = TooltipAmount.One(fencePercent, 0, "%"),
            });
        }

        // The robbed person by name ("Stolen from: Barman", Observed); a mark naming no character (the original's non-character owner) names the
        // faction; an owner gone from the world, "Stolen" (FUN_1407a0ea0).
        if (t.StolenFrom >= 0) lines.Add(StolenRow(t));
    }

    /// <summary>
    /// The <c>Stolen from:</c> row of a stolen item: the robbed character's name, a faction-only mark's faction, else <c>Stolen</c>.
    /// </summary>
    TooltipLine StolenRow(ItemTip t)
    {
        var owner = t.StolenOwner ?? player.ShownFactionName(t.StolenFrom);

        return owner is { Length: > 0 }
            ? new("Stolen from:", owner, TooltipTone.Bad, TooltipTone.Bad)
            : new("Stolen", "", TooltipTone.Bad);
    }

    /// <summary>
    /// Ammunition's damage and shots.
    /// </summary>
    static void AddAmmunitionRows(List<TooltipLine> lines, ItemTip t, int function)
    {
        if (function == 16)
        {
            // Ammunition (FUN_1407ae130, Verified by disassembly): Damage = the item's quality x 0.01 then "x"; Shots = the charges left / the full
            // charge, each truncated.
            float ammo = t.Quality * 0.01f;
            lines.Add(new TooltipLine("Damage:", ammo.ToString("G6", CultureInfo.InvariantCulture) + "x", TooltipTone.Main, TooltipTone.Main)
            {
                Amount = TooltipAmount.One(ammo, 2, "x"),
            });
            int shots = (int)t.Charges;
            lines.Add(new TooltipLine("-Shots", $"{shots}/{(int)t.MaxCharges}", TooltipTone.Main, TooltipTone.Main)
            {
                Amount = TooltipAmount.One(shots, 0),
            });
        }
    }

    /// <summary>
    /// The value and sell value: a trade's prices with the trader's mark-up, else the plain prices.
    /// </summary>
    void AddPriceRows(List<TooltipLine> lines, ItemTip t)
    {
        if (t.Trade is { } trade)
        {
            // Value and Sell value: one unit's prices (slot 81), with the trader factor as a mark-up in the bad colour (FUN_14079e7a0).
            int percent = trade.PriceFactor > 1 ? (int)((trade.PriceFactor - 1) * 100)
                : trade.PriceFactor < 1 ? (int)((1 - trade.PriceFactor) * 100)
                : 0;
            string suffix = trade.PriceFactor == 1 ? "" : $" ({(trade.PriceFactor > 1 ? "+" : "-")}{percent}%)";

            // A buyback price is the exact refund, not marked up.
            lines.Add(PriceRow("-Value", trade.Value, trade.Buyback && !t.Goods ? "" : suffix));
            lines.Add(PriceRow("-Sell value", trade.SellValue, trade.Buyback && t.Goods ? "" : suffix));
        }
        else if (player.PricesOf?.Invoke(t) is { } prices)
        {
            // Outside a trade: the plain prices, no trader (the inventory tooltip prints them all the time).
            lines.Add(PriceRow("-Value", prices.Value, ""));
            lines.Add(PriceRow("-Sell value", prices.Sell, ""));
        }
    }

    /// <summary>
    /// A trade item's average price and, while trading, its mark-up.
    /// </summary>
    void AddAveragePriceRows(List<TooltipLine> lines, ItemTip t, Data.Fcs.FcsRecordType? type)
    {
        // A trade item's average price follows the prices, in and out of a trade; while trading, the mark-up of the town and trader factors, Bad
        // above 1 and Good below (FUN_1407ae130).
        if (type == Data.Fcs.FcsRecordType.Item && player.PricesOf?.Invoke(t) is { Average: { } average })
        {
            lines.Add(PriceRow("-Avg. Price", average, ""));

            if (t.Trade is { } quote)
            {
                float markup = quote.MarketFactor * quote.PriceFactor;
                int percent = (int)(markup * 100);
                lines.Add(new TooltipLine("-Price mark-up", percent.ToString(CultureInfo.InvariantCulture) + "%", TooltipTone.Ink,
                    markup < 1 ? TooltipTone.Good : TooltipTone.Bad)
                {
                    Amount = TooltipAmount.One(percent, 0, "%"),
                });
            }
        }
    }

    /// <summary>
    /// The body part a LOCATIONAL_DAMAGE record id names, for the health panel's order of an armour's coverage rows; null when the record is not
    /// in the game data.
    /// </summary>
    BodyPartTemplate? BodyPartOf(string id) => ItemRecordOf?.Invoke(id) is { } part ? BodyPartTemplate.From(part) : null;

    /// <summary>
    /// An armour piece's closing rows: its tail, the record's description and the crafter.
    /// </summary>
    void AddArmourTail(List<TooltipLine> lines, ItemTip t, GameRecord? record, ArmourData armour)
    {
        lines.AddRange(ArmourTooltip.Tail(armour, id => player.RecordName?.Invoke(id), BodyPartOf, t.Level).Select(ArmourRow));

        // Then a blank row and the record's description; for a piece with a crafter's name another blank row, the heading and a paragraph naming
        // the smith and the player's faction (FUN_1407a33a0, Observed: docs/game/ui-screens.md "Item tooltip"). Paragraphs wrap at the tooltip's
        // width without widening it.
        if (record?.GetShownString("description") is { Length: > 0 } description)
        {
            lines.Add(new(" "));
            lines.Add(new(description, "", TooltipTone.Title, Paragraph: true));
        }

        if (t.Crafter.Length > 0)
        {
            var (crafter, faction) = CraftedBy(t);
            lines.Add(new(" "));
            lines.Add(new(Loc.Tr("[Crafted by {1}]", crafter), "", TooltipTone.Title));
            if (CrafterPlayersLine(t) is { } players) lines.Add(players);
            lines.Add(new(t.Level >= 70 ? Loc.Tr("High quality armour crafted by the renowned smith {1} of {2}.", crafter, faction)
                : Loc.Tr("Crafted by the smith {1} of {2}.", crafter, faction), "", TooltipTone.Title, Paragraph: true));
        }
    }

    /// <summary>
    /// Shackles' closing rows, in place of an armour piece's tail (LockedArmour's first tooltip function, <c>FUN_1407a4ec0</c>, after the armour's
    /// rows; its second adds nothing; docs/game/ui-screens.md "Item tooltip"): State, Strength while the lock is not broken, and the record's
    /// description with the lock's sentence after it.
    /// </summary>
    static void AddLockRows(List<TooltipLine> lines, GameRecord? record, Simulation.Items.ItemLockView l)
    {
        lines.Add(new(Loc.Tr("State:"), LockState(l), TooltipTone.Main, l.Locked ? TooltipTone.Bad : TooltipTone.Good));
        if (!l.Broken) lines.Add(new(Loc.Tr("Strength:"), Loc.Tr("lvl {1,num}", l.Strength), TooltipTone.Main, TooltipTone.Main));

        // The description and the sentence are one paragraph, joined by ". " whatever the description ends with, as the original joins them.
        string description = record?.GetShownString("description") ?? "";
        lines.Add(new(description + ". " + LockSentence(l), "", TooltipTone.Ink, Paragraph: true));
    }

    /// <summary>
    /// The State row's value: Broken, "Locked:" with the lock's level after it in the Main colour, or Unlocked.
    /// </summary>
    static string LockState(Simulation.Items.ItemLockView l)
    {
        if (l.Broken) return Loc.Tr("Broken");
        if (!l.Locked) return Loc.Tr("Unlocked");

        return Loc.Tr("Locked:") + " " + PlayerInterface.Tag(PlayerInterface.MainColour) + Loc.Tr("lvl {1,num}", l.Level);
    }

    /// <summary>
    /// The sentence after the description, in its own colour tag: broken or unlocked (Good, free to take off), locked while worn, or locked
    /// shackles not worn, which warn that they cannot come off once locked on (Bad).
    /// </summary>
    static string LockSentence(Simulation.Items.ItemLockView l)
    {
        string good = PlayerInterface.Tag(PlayerInterface.GoodColour), bad = PlayerInterface.Tag(PlayerInterface.BadColour);
        if (l.Broken) return good + Loc.Tr("This item is broken and can be freely removed at any time.");
        if (!l.Locked) return good + Loc.Tr("This item is unlocked and can be freely removed at any time.");
        if (l.LockedOn)
        {
            return bad
                + Loc.Tr("This item is locked in place and cannot be removed. You can try to pick the lock, find a saw, or use brute strength.");
        }

        return bad + Loc.Tr("Warning: Once this item is locked in place it cannot be removed!");
    }

    /// <summary>
    /// An item's charges and quality (not food or ammunition).
    /// </summary>
    static void AddChargeRows(List<TooltipLine> lines, ItemTip t, Data.Fcs.FcsRecordType? type, int function)
    {
        if (type == Data.Fcs.FcsRecordType.Item && function is not (3 or 16))
        {
            if (t.MaxCharges > 1)
            {
                lines.Add(Row("Charges", $"{Number(t.Charges)}/{Number(t.MaxCharges)}") with
                {
                    Amount = TooltipAmount.One(t.Charges, DecimalsOf(t.Charges)),
                });
            }

            // FUN_1407ae130: shown whenever the quality is not 1 (an ITEM carries its record's quality, 1 unless the data sets it).
            if (t.Quality != 1)
            {
                lines.Add(Row("Quality", $"{Number(t.Quality)}/100") with
                {
                    Amount = TooltipAmount.One(t.Quality, DecimalsOf(t.Quality)),
                });
            }
        }
    }

    /// <summary>
    /// A map item's note, one row per line, the right-click and location hints in cyan.
    /// </summary>
    void AddMapNoteRows(List<TooltipLine> lines, ItemTip t)
    {
        if ((t.MapNote ?? player.WorldMap.MapItemCaption(t.Record)) is { Length: > 0 } note)
        {
            foreach (string row in note.Split('\n'))
            {
                bool cyan = row.StartsWith("[Right", StringComparison.Ordinal) || row.StartsWith("[Location", StringComparison.Ordinal);
                lines.Add(new(row, "", cyan ? TooltipTone.Cyan : TooltipTone.Ink));
            }
        }
    }

    /// <summary>
    /// An item row: the label after a hyphen, in ink, and its value.
    /// </summary>
    static TooltipLine Row(string label, string value, TooltipTone valueTone = TooltipTone.Ink) => new("-" + label, value, TooltipTone.Ink, valueTone);

    /// <summary>
    /// An item row that also carries <paramref name="amount"/> for comparison.
    /// </summary>
    static TooltipLine NumberRow(string label, string value, TooltipAmount amount, TooltipTone valueTone = TooltipTone.Ink) =>
        Row(label, value, valueTone) with { Amount = amount };

    /// <summary>
    /// A price row: the cats, and the mark-up suffix while trading.
    /// </summary>
    static TooltipLine PriceRow(string key, long cats, string suffix) =>
        new(key, "c." + TradeWindows.Money(cats), TooltipTone.Ink, TooltipTone.Ink, suffix, TooltipTone.Bad)
        {
            Amount = TooltipAmount.One(cats, 0, money: true),
        };

    /// <summary>
    /// A number with two decimals.
    /// </summary>
    static string Fixed2(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>
    /// Decimal places <see cref="Number"/> prints for <paramref name="v"/>.
    /// </summary>
    static int DecimalsOf(float v) => v == MathF.Truncate(v) ? 0 : 1;

    /// <summary>
    /// Signed percent rows (FUN_14079f650): (int) of the value truncated, none at 0, +N% Good or N% Bad.
    /// </summary>
    static void Signed(List<TooltipLine> lines, string label, float value)
    {
        int n = (int)value;
        if (n != 0)
            lines.Add(NumberRow(label, (n > 0 ? "+" : "") + n.ToString(CultureInfo.InvariantCulture) + "%",
                TooltipAmount.One(n, 0, "%"), n > 0 ? TooltipTone.Good : TooltipTone.Bad));
    }

    /// <summary>
    /// A crossbow's class, gun numbers, ammunition, damage multipliers and weight.
    /// </summary>
    void AddCrossbowRows(List<TooltipLine> lines, ItemTip t, CrossbowData bow, CombatDatabase combat, float unitWeight)
    {
        // A crossbow's own rows (FUN_1407b0750, Observed): the gun's numbers at the item's level x 0.01 (CrossbowData.At), the weight whole kg
        // truncated.
        var gun = CrossbowInstance.Create(t.Level * 0.01f, bow, combat.Constants, RangedDamageMultiplier?.Invoke() ?? 1).Stats;

        string I(float v) => ((int)v).ToString(CultureInfo.InvariantCulture);

        var unit = player.SpeedUnit;

        lines.Add(new("Crossbow class", "", TooltipTone.Main));
        int pierceMin = (int)gun.PierceMin, pierceMax = (int)gun.PierceMax;
        lines.Add(NumberRow("Damage:", I(gun.PierceMin) + "-" + I(gun.PierceMax), TooltipAmount.Pair(pierceMin, pierceMax, 0), TooltipTone.Main));
        lines.Add(NumberRow("Accuracy deviation:", Fixed2(gun.AccuracyDeviation) + " degrees",
            TooltipAmount.One(gun.AccuracyDeviation, 2, "degrees"), TooltipTone.Main));
        lines.Add(NumberRow("Reload time:", Fixed2(gun.ReloadMin) + "-" + Fixed2(gun.ReloadMax) + "s",
            TooltipAmount.Pair(gun.ReloadMin, gun.ReloadMax, 2, "s"), TooltipTone.Main));
        int range = (int)WeaponUnits.Of(gun.Range, unit), velocity = (int)WeaponUnits.Velocity(gun.ShotSpeed * 0.23f, unit);
        lines.Add(NumberRow("Range:", WeaponUnits.Compact(range, unit),
            TooltipAmount.One(range, 0, unit == SpeedUnit.Kmh ? "m" : "yd"), TooltipTone.Main));
        lines.Add(NumberRow("Velocity:", WeaponUnits.VelocityText(velocity, unit),
            TooltipAmount.One(velocity, 0, unit == SpeedUnit.Kmh ? "m/s" : "ft/s"), TooltipTone.Main));
        lines.Add(NumberRow("Blood loss:", Fixed2(bow.BleedMult) + "x", TooltipAmount.One(bow.BleedMult, 2, "x"), TooltipTone.Main));
        lines.Add(NumberRow("Required skill:", bow.AccuracyPerfectSkill.ToString(CultureInfo.InvariantCulture),
            TooltipAmount.One(bow.AccuracyPerfectSkill, 0), TooltipTone.Main));
        lines.Add(new("---------------", "", TooltipTone.Grey));
        lines.Add(Row("Ammunition type:", AmmoNames(bow), TooltipTone.Main));
        Signed(lines, "Damage vs robots", (bow.RobotDamageMult - 1) * 100);
        Signed(lines, "Damage vs humans", (bow.HumanDamageMult - 1) * 100);
        Signed(lines, "Damage vs animals", (bow.AnimalDamageMult - 1) * 100);
        lines.Add(new("----------------", "", TooltipTone.Grey));
        int crossbowKg = (int)unitWeight;
        lines.Add(NumberRow("Weight", crossbowKg.ToString(CultureInfo.InvariantCulture) + " kg", TooltipAmount.One(crossbowKg, 0, "kg")));
    }

    /// <summary>
    /// The class line of a weapon naming a code mod's skill (WEAPON <c>meitou skill</c>, Meitou only): the skill's label as the mod gave it; null for
    /// any other weapon, which takes its category's line.
    /// </summary>
    static string? ModSkillClass(WeaponData weapon) =>
        weapon.ModSkill is { } id && Simulation.Bodies.ModSkills.Find(id) is { } skill ? skill.Label + " class" : null;

    /// <summary>
    /// The crossbow's "Ammunition type:" value: the ammo item's name, "???" without one or without a name; Meitou: a crossbow with a
    /// <c>meitou ammo</c> list names every kind it loads, in its order, joined by ", " (docs/modding.md "Ammunition").
    /// </summary>
    string AmmoNames(CrossbowData bow)
    {
        string Name(string id) => id.Length > 0 && player.RecordName?.Invoke(id) is { Length: > 0 } name ? name : "???";

        if (bow.AmmoCount <= 1) return Name(bow.AmmoCount == 0 ? "" : bow.AmmoAt(0));

        var names = new string[bow.AmmoCount];
        for (int k = 0; k < names.Length; k++) names[k] = Name(bow.AmmoAt(k));
        return string.Join(", ", names);
    }

    /// <summary>
    /// A weapon's class, damage, multipliers, bonuses and weight (<see cref="WeaponStats"/>).
    /// </summary>
    void AddWeaponRows(List<TooltipLine> lines, ItemTip t, WeaponData weapon, CombatDatabase combat)
    {
        var maker = combat.Manufacturer(t.Company) ?? WeaponManufacturer.Neutral;
        var stats = WeaponStats.Compute(t.Level * 0.01f, weapon, maker, combat.WeaponMaterial(t.Material) ?? WeaponMaterial.None, combat.Constants);
        string? className = ModSkillClass(weapon) ?? weapon.SkillCategory switch
        {
            (int)WeaponCategory.Katanas => "Katana class",
            (int)WeaponCategory.Sabres => "Sabre class",
            (int)WeaponCategory.Blunt => "Blunt weapon class",
            (int)WeaponCategory.Heavy => "Heavy weapons class",
            (int)WeaponCategory.Hackers => "Hacker class",
            (int)WeaponCategory.Bow => "Crossbow class",
            (int)WeaponCategory.Polearms => "Polearm class",
            _ => null,
        };
        if (className is not null) lines.Add(new(className, "", TooltipTone.Main));

        lines.Add(NumberRow("Cutting damage", Fixed2(stats.CutMultiplier), TooltipAmount.One(stats.CutMultiplier, 2), TooltipTone.Main));
        lines.Add(NumberRow("Blunt damage", Fixed2(stats.BluntMultiplier), TooltipAmount.One(stats.BluntMultiplier, 2), TooltipTone.Main));
        lines.Add(NumberRow("Blood loss", Fixed2(weapon.BleedMult), TooltipAmount.One(weapon.BleedMult, 2), TooltipTone.Main));
        Signed(lines, "Armour penetration", weapon.ArmourPenetration * 100);
        Signed(lines, "Damage vs robots", (weapon.RobotDamageMult - 1) * 100);
        Signed(lines, "Damage vs humans", (weapon.HumanDamageMult - 1) * 100);
        Signed(lines, "Damage vs animals", (weapon.AnimalDamageMult - 1) * 100);

        foreach (var (race, percent) in weapon.RaceDamage)
        {
            if (player.RecordName?.Invoke(race) is { Length: > 0 } raceName)
                Signed(lines, Loc.Tr("Damage vs") + " " + raceName, percent - 100);
        }

        if (stats.AttackMod != 0)
        {
            lines.Add(NumberRow("Attack bonus", stats.AttackMod.ToString(CultureInfo.InvariantCulture),
                TooltipAmount.One(stats.AttackMod, 0), stats.AttackMod < 0 ? TooltipTone.Bad : TooltipTone.Good));
        }

        if (stats.DefenceMod != 0)
        {
            lines.Add(NumberRow("Defence bonus", stats.DefenceMod.ToString(CultureInfo.InvariantCulture),
                TooltipAmount.One(stats.DefenceMod, 0), stats.DefenceMod < 0 ? TooltipTone.Bad : TooltipTone.Good));
        }

        if (stats.IndoorsMod != 0)
        {
            lines.Add(NumberRow(stats.IndoorsMod < 0 ? "Indoors penalty" : "Indoors bonus",
                stats.IndoorsMod.ToString(CultureInfo.InvariantCulture), TooltipAmount.One(stats.IndoorsMod, 0),
                stats.IndoorsMod < 0 ? TooltipTone.Bad : TooltipTone.Good));
        }

        lines.Add(new("----------------", "", TooltipTone.Grey));
        int weaponKg = (int)stats.Weight;
        lines.Add(NumberRow("Weight", weaponKg.ToString(CultureInfo.InvariantCulture) + " kg", TooltipAmount.One(weaponKg, 0, "kg")));
    }

    /// <summary>
    /// Any other item: an armour's or prosthetic's rows, the weight, and an armour's weather protections.
    /// </summary>
    static void AddWeightRows(List<TooltipLine> lines, ItemTip t, Data.Fcs.FcsRecordType? type, ArmourData? armour, List<TooltipLine>? armourHead,
        List<TooltipLine>? limbRows, float unitWeight)
    {
        // Armour: grade, class and material, resistances (ArmourTooltip; docs/game/ui-screens.md "Item tooltip").
        if (armourHead is not null) lines.AddRange(armourHead);
        if (limbRows is not null) lines.AddRange(limbRows);

        // "{n} x {unit} kg ({total} kg)" for a stack.
        // An armour piece and a backpack print whole kilograms, truncated (FUN_1407a1650, FUN_1407aa090, Observed).
        bool wholeKg = armour is not null || type == Data.Fcs.FcsRecordType.Container;
        string weightText = wholeKg ? ((int)unitWeight).ToString(CultureInfo.InvariantCulture) + " kg"
            : (t.Quantity > 1 ? $"{t.Quantity} x " : "") + Number(unitWeight) + " kg" + (t.Quantity > 1 ? $" ({Number(t.Weight)} kg)" : "");
        float weightAmount = wholeKg ? (int)unitWeight : unitWeight;
        int weightDecimals = wholeKg ? 0 : DecimalsOf(unitWeight);
        lines.Add(NumberRow("Weight", weightText, TooltipAmount.One(weightAmount, weightDecimals, "kg")));

        // "[Weather Protections]" (Main), then per weather kind of the piece's set, in kind order, "-{kind}" and its weather protection amount as
        // a whole percent, both Good (FUN_1407a1650).
        if (armour is { WeatherProtection.Count: > 0 })
        {
            lines.Add(new("[" + Loc.Tr("Weather Protections") + "]", "", TooltipTone.Main));
            int weather = (int)(armour.WeatherProtectionAmount * 100);
            string amount = Loc.Tr("{1,num}%", weather);
            foreach (var kind in armour.WeatherProtection.Distinct().Order())
            {
                lines.Add(new TooltipLine("-" + Loc.Tr(WeatherKindName(kind)), amount, TooltipTone.Good, TooltipTone.Good)
                {
                    Amount = TooltipAmount.One(weather, 0, "%"),
                });
            }
        }
    }

    /// <summary>
    /// A weapon's closing rows after its description (<c>FUN_14079fe80</c>, <b>Observed</b>): a blank row, <c>[Model # {model}]</c> in its level's
    /// grade colour, then <c>[Manufactured by {company}]</c> and the company's description, or for a crafted weapon <c>[Crafted by {smith}]</c> and a
    /// sentence naming the smith and the player's faction (the masterful one from level 45).
    /// </summary>
    IEnumerable<TooltipLine> WeaponTail(ItemTip t, string? model)
    {
        yield return new(" ");

        // MyGUI prints "##" as one '#'.
        if (model is not null)
        {
            yield return new("[" + Loc.Tr("Model ##").Replace("##", "#", StringComparison.Ordinal) + " " + model + "]", "",
                GradeTone(WeaponGrade(t.Level)));
        }

        if (t.Crafter.Length > 0)
        {
            var (crafter, faction) = CraftedBy(t);
            yield return new("[" + Loc.Tr("Crafted by {1}", crafter) + "]", "", TooltipTone.Main);
            if (CrafterPlayersLine(t) is { } players) yield return players;
            yield return new(t.Level >= 45 ? Loc.Tr("A masterful weapon crafted by the renowned smith {1} of {2}.", crafter, faction)
                : Loc.Tr("Crafted by the smith {1} of {2}.", crafter, faction), "", TooltipTone.Ink, Paragraph: true);
        }
        else if (t.Company.Length > 0 && ItemRecordOf?.Invoke(t.Company) is { } company)
        {
            yield return new("[" + Loc.Tr("Manufactured by") + " " + company.ShownName() + "]", "", TooltipTone.Main);
            if (company.GetShownString("company description") is { Length: > 0 } about)
                yield return new(about, "", TooltipTone.Ink, Paragraph: true);
        }
    }

    /// <summary>
    /// The smith's name as shown and the faction the crafted-by sentence names: the clan stamped in a multiplayer game, else the viewer's
    /// (the original's single player crafted everything signed).
    /// </summary>
    (string Crafter, string Faction) CraftedBy(ItemTip t)
    {
        string crafter = player.ShownName("character", "", t.Crafter, 0, ShownPlace.Tooltip);
        string faction = t.CrafterClan.Length > 0 ? player.ShownFactionName(t.CrafterClan) : player.PlayerFactionName?.Invoke() ?? "";

        return (crafter, faction);
    }

    /// <summary>
    /// Meitou's line under the crafted-by heading naming the players of the smith's clan when the item was made; null for an item crafted outside
    /// a multiplayer game.
    /// </summary>
    static TooltipLine? CrafterPlayersLine(ItemTip t)
    {
        if (t.CrafterPlayers.Length == 0) return null;

        bool several = t.CrafterPlayers.Contains(", ", StringComparison.Ordinal);
        return new(several ? Loc.Tr("Players: {1}", t.CrafterPlayers) : Loc.Tr("Player: {1}", t.CrafterPlayers), "", TooltipTone.Main);
    }

    #endregion

    #region Medical tooltips

    // The medical panel's tooltips (the medical section <c>FUN_14088a8f0</c>, docs/game/ui-screens.md "Tooltips"): one on each row's
    // <c>LifeBarNTooltip</c> widget and one on the health word, as far as Meitou models the states they describe.
    /// <summary>
    /// The colour tag of the Meitou UI's threshold lines under a medical tooltip (the grey tone); each line carries its own, as the tooltip reads
    /// the tag per line.
    /// </summary>
    const string LimitTag = "#777777";

    /// <summary>
    /// The Blood row: the race's bleed rate multiplier, Bad above 1 and Good below.
    /// </summary>
    internal static string BloodTip(float rate) =>
        (rate > 1 ? "#59231a" : rate < 1 ? "#a8b774" : "") + Loc.Tr("Racial bleed rate multiplier: x{1,num=fix,p=2}", rate);

    /// <summary>
    /// A body part's row. With h its flesh (no splint: the original's tests read it alone), d the pending healing, s the stun and m the maximum:
    /// destroyed (h + d - s at or below -m) says so; below 0 a robotic limb "does not degenerate", a vital part above the KO point is "dangerous"
    /// (death at -m; unconscious: regain consciousness before the KO point) and at it "critical", any other part "getting worse"; from 0 a part more
    /// than 20 short of m needs bandaging (robotic: plainly), less than 5 % short (healing and stun within 5) is okay or healing, else bandaging is
    /// not urgent; okay or healing, wear above 5 adds a wear line. Under 60 left a line on what the damage affects follows. A lost limb (a stump)
    /// says only that it is gone forever. The original's kick line is not modelled.
    /// </summary>
    internal static string PartTip(HealthPartView part, float? koPoint, bool unconscious)
    {
        if (part.Limb == Simulation.Bodies.LimbState.Stump) return Loc.Tr("This limb is gone forever.");

        float h = part.Flesh, d = part.Bandage, s = part.Stun, m = part.Maximum;
        string text;

        if (h + d - s <= -m)
        {
            text = Loc.Tr(part.Vital
                ? "Your {1} is totally destroyed. It's probably the reason you are dead."
                : "Your {1} is totally destroyed. Lucky it's not something you need to live.", part.Name);
        }
        else if (h + d < 0)
        {
            if (!part.Vital)
            {
                text = Loc.Tr(part.Robotic
                    ? "This limb is severely damaged and in need of repairs. Luckily though skeleton limbs don't degenerate."
                    : "This wound is getting worse. You need first aid.");
            }
            else if (koPoint is { } ko && h + d >= ko)
            {
                text = !unconscious ? Loc.Tr("This is a dangerous wound and is getting worse. Get some medical attention fast.  Death at {1}", (int)-m)
                    : "#59231a" + Loc.Tr("This is a dangerous wound and is getting worse. "
                        + "If you can regain consciousness before it goes below {1,num} then you could save yourself.\n"
                        + "If it goes below that then you will have to hope you get rescued by somebody else.\n", (int)ko)
                      + Loc.Tr("You will die at {1}", (int)-m);
            }
            else text = Loc.Tr("This is a critical wound. If it doesn't get medical treatment you will die.");
        }
        else if (m - h - d > 20)
        {
            text = Loc.Tr(!part.Vital && part.Robotic ? "Your {1} needs bandaging." : "Your {1} needs bandaging, it's slowly getting worse.",
                part.Name);
        }
        else if (m * 0.95f - s <= d + h)
            text = Loc.Tr(d + s <= 5 ? "Your {1} is okay." : "Your {1} is in the process of healing.", part.Name) + WearLine(part.Wear);
        else text = Loc.Tr("Your {1} needs bandaging, but it's not urgent.", part.Name);

        float left = h + d - s;

        if (left > 0 && left < 60)
        {
            string? affects = part.Vital ? "Your stats will be negatively affected."
                : part.Type == BodyPartType.Leg ? "Your movement speed will be negatively affected."
                : part.Type == BodyPartType.Arm ? "Your combat and manual labour skills will be negatively affected."
                : null;
            if (affects is not null) text += "\n" + Loc.Tr(affects);
        }

        return text;
    }

    /// <summary>
    /// The okay or healing row's wear line (docs/game/ui-screens.md "Tooltips"), in the Bad colour: none up to 5 points, then up to 40 the Skeleton
    /// Bed hint, above it the manual's.
    /// </summary>
    static string WearLine(float wear)
    {
        if (wear <= 5) return "";

        string line = wear <= 40
            ? "You have {1} points of wear damage, this detracts from your max health and can be fixed at a Skeleton Bed."
            : "You have {1} points of wear damage. The manual recommends you find a Skeleton Bed for maintenance.";
        return "\n#59231a" + Loc.Tr(line, (int)wear);
    }

    /// <summary>
    /// A body part's arrows, the same section's row test (docs/game/ui-screens.md "Medical rows"; h, d, s, m and the KO point as in
    /// <see cref="PartTip"/>): "!!!" when destroyed; below 0 (h + d) "&lt;&lt;" on a part that is neither vital nor robotic, "&lt;&lt;!!" on a vital
    /// one at or under the KO point (none above it); from 0, "&lt;" while more than 20 short of m (a robotic non-vital part excepted); else none. The
    /// bandage counts in the test, the splint does not.
    /// </summary>
    internal static string PartArrows(HealthPartView part, float? koPoint)
    {
        float h = part.Flesh, d = part.Bandage, s = part.Stun, m = part.Maximum;
        if (h + d - s <= -m) return "!!!   ";

        if (h + d < 0)
        {
            if (!part.Vital) return part.Robotic ? "" : "<<   ";

            return koPoint is { } ko && h + d >= ko ? "" : "<<!!   ";
        }

        return (m - h) - d > 20 && !(!part.Vital && part.Robotic) ? "<   " : "";
    }

    /// <summary>
    /// The Hunger row (0..3; Meitou keeps no stomach store, so the original's recovering texts never show): above 2 well fed, above 1 malnourished,
    /// else starving, or passed out alone or with squad mates to feed it. The malnourished row takes the Hungry health word's sentence and the
    /// starving row the Starving word's, in place of the original's rows that print the stat penalty and the pass-out threshold; the Meitou UI
    /// shows those thresholds under it (<see cref="HungerLimits"/>).
    /// </summary>
    internal static string HungerTip(float hunger, bool unconscious, int squadSize) =>
        hunger > 2 ? Loc.Tr("You are well fed and currently have no problem.")
        : hunger > 1 ? Loc.Tr("You are hungry and suffering from malnutrition. Your stats and strength will be affected, "
            + "you need to get some food as soon as possible.")
        : !unconscious ? Loc.Tr("You are starving to death. Get some food fast.")
        : squadSize < 2 ? Loc.Tr("You have passed out from starvation. You're all alone and going to die. Nobody cares.")
        : Loc.Tr("You have passed out from starvation. One of your squad mates will have to feed you or you're going to die.");

    /// <summary>
    /// The KO point line's tooltip (<c>FUN_140895350</c>).
    /// </summary>
    internal static string KoPointTip(float koPoint) =>
        Loc.Tr("When an injury to a body part goes below your KO point of {1,num} then you are down for good. "
            + "Your body will enter a coma and won't regain consciousness until all critical body parts have healed above 0.", (int)koPoint);

    /// <summary>
    /// The Meitou UI's line under the Blood row's tooltip: the blood under which the character is out now (<c>MedicalState.BloodDownBelow</c>) and
    /// the one under which it dies (-capacity, docs/game/character-stats.md "Blood and KO").
    /// </summary>
    internal static string BloodLimits(float downBelow, float capacity) =>
        LimitTag + Loc.Tr("Unconscious below {1}, dead at {2}.", (int)downBelow, (int)-capacity);

    /// <summary>
    /// The Meitou UI's lines under a body part's tooltip (docs/game/character-stats.md "Blood and KO", "Cut-off and leg loss"): a vital part's
    /// thresholds (a blow leaving it under 0 knocks out, under the KO point it keeps the character down, under -M it kills); an arm's or a leg's
    /// effect, then that it is not fatal and, when a blow can cut it off, below -M. None for a stump or another part.
    /// </summary>
    internal static string? PartLimits(HealthPartView part, float? koPoint)
    {
        if (part.Limb == Simulation.Bodies.LimbState.Stump) return null;

        int destroyedBelow = (int)-part.Maximum;

        if (part.Vital)
        {
            if (koPoint is not { } ko) return null;

            return LimitTag + Loc.Tr("Vital part. Knocked out when hit below 0, down for good below {1}, dead at {2}.", (int)ko, destroyedBelow);
        }

        string? effect = part.Type switch
        {
            BodyPartType.Arm => "If damaged or lost, may prevent certain actions.",
            BodyPartType.Leg => "If damaged, may slow running or prevent standing.",
            _ => null,
        };
        if (effect is null) return null;

        string robot = part.Robotic ? Loc.Tr("Robot limb.") + " " : "";
        string loss = part.Severable ? Loc.Tr("Not fatal. Can be cut off below {1}.", destroyedBelow) : Loc.Tr("Not fatal.");
        return LimitTag + robot + Loc.Tr(effect) + "\n" + LimitTag + loss;
    }

    /// <summary>
    /// The Meitou UI's armour block under a body part's tooltip (<see cref="HealthPartView.Armour"/>): overall coverage, expected blunt, cut,
    /// cut-efficiency (when below 100%) and harpoon resistances (with full-stack maximum in parentheses when partial coverage raises the whole
    /// number), and each covering piece in worn order; a single grey line when no piece covers a non-animal's non-stump part.
    /// </summary>
    internal static string? PartArmour(HealthPartView part, bool animal)
    {
        if (part.Limb == Simulation.Bodies.LimbState.Stump) return null;
        if (part.Armour is not { Pieces.Count: > 0 } a) return animal ? null : LimitTag + Loc.Tr("No Armour Coverage");

        int cov = a.Coverage >= 1f ? 100 : Math.Clamp((int)MathF.Floor(a.Coverage * 100f + 1e-4f), 0, 99);
        var sb = new System.Text.StringBuilder();
        sb.Append(" \n");
        sb.Append(CyanTag).Append('[').Append(Loc.Tr("Armour")).Append(']');
        AppendArmourStat(sb, Loc.Tr("Coverage"), cov.ToString(CultureInfo.InvariantCulture) + "%");
        AppendArmourStat(sb, Loc.Tr("Blunt resistance"), ArmourPercent(a.Blunt, a.MaxBlunt));
        AppendArmourStat(sb, Loc.Tr("Cut resistance"), ArmourPercent(a.Cut, a.MaxCut));
        if (a.Cut > 0 && a.CutEfficiency < 1f)
            AppendArmourStat(sb, Loc.Tr("Cut resistance efficiency"), ((int)(a.CutEfficiency * 100f)).ToString(CultureInfo.InvariantCulture) + "%");

        AppendArmourStat(sb, Loc.Tr("Harpoon resistance"), ArmourPoints(a.Pierce, a.MaxPierce));

        for (int i = 0; i < a.Pieces.Count; i++)
        {
            var piece = a.Pieces[i];
            sb.Append('\n').Append(LimitTag).Append('-').Append(piece.Name)
                .Append('\t').Append(LimitTag).Append(piece.Coverage.ToString(CultureInfo.InvariantCulture)).Append('%');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Appends one armour statistic row (<c>-Label</c> in Title tone, <paramref name="value"/> in Main tone).
    /// </summary>
    static void AppendArmourStat(System.Text.StringBuilder sb, string label, string value) =>
        sb.Append('\n').Append(TitleTag).Append('-').Append(label).Append('\t').Append(MainTag).Append(value);

    /// <summary>
    /// A body part's resistance percentage (truncated whole percent, as <see cref="ArmourTooltip"/>), adding the full-stack maximum in parentheses
    /// when partial coverage raises it above the expected value.
    /// </summary>
    static string ArmourPercent(float avg, float max)
    {
        int avgInt = (int)(avg * 100f);
        int maxInt = (int)(max * 100f);
        return maxInt > avgInt ? Loc.Tr("{1}% (max {2}%)", avgInt, maxInt) : avgInt.ToString(CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    /// A body part's flat harpoon resistance in points (truncated whole number, as <see cref="ArmourTooltip"/>), adding the full-stack maximum in
    /// parentheses when partial coverage raises it above the expected value.
    /// </summary>
    static string ArmourPoints(float avg, float max)
    {
        int avgInt = (int)avg;
        int maxInt = (int)max;
        string avgText = Loc.Tr("{1,num} pts", avgInt);
        return maxInt > avgInt ? Loc.Tr("{1} (max {2})", avgText, maxInt) : avgText;
    }

    /// <summary>
    /// The Meitou UI's line under the Hunger row's tooltip (docs/game/character-stats.md "Hunger and starvation"): the stat penalty from
    /// <c>MedicalState.StatPenaltyBelow</c>, the starvation knock-out point when it is above 0 (else the character never passes out) and death at
    /// 0, in the bar's units (x 100).
    /// </summary>
    internal static string HungerLimits(float starvationKoPoint)
    {
        int penalty = (int)(Simulation.Bodies.MedicalState.StatPenaltyBelow * 100);

        string line = starvationKoPoint > 0
            ? Loc.Tr("Stat penalty below {1}, passes out below {2}, starves at 0.", penalty, (int)(starvationKoPoint * 100))
            : Loc.Tr("Stat penalty below {1}, starves at 0.", penalty);
        return LimitTag + line;
    }

    /// <summary>
    /// The tone of a grade's name (<c>ItemGrade0</c> to <c>ItemGrade4</c> of kenshi_colours.xml; Specialist and Masterwork share the last).
    /// </summary>
    internal static TooltipTone GradeTone(int grade) =>
        grade switch { 0 => TooltipTone.Grade0, 1 => TooltipTone.Grade1, 2 => TooltipTone.Grade2, 3 => TooltipTone.Grade3, _ => TooltipTone.Grade4 };

    /// <summary>
    /// A weapon's grade colour by its level (<c>FUN_1401625c0</c>, <b>Observed</b>): below 16, 36, 51, 66, up to 80, above 80.
    /// </summary>
    internal static int WeaponGrade(int level) => Simulation.Trading.ShopQuality.WeaponGrade(level);

    /// <summary>
    /// Returns the quality grade tier (<c>0..5</c>) of the item cell registered under <paramref name="itemKey"/> (weapons, crossbows, armour,
    /// robotic limbs), or <see langword="null"/> for non-graded items.
    /// </summary>
    internal int? ItemGrade(string itemKey)
    {
        if (!ItemTips.TryGetValue(itemKey, out var tip) || ItemRecordOf?.Invoke(tip.Record) is not { } record) return null;
        return record.Type switch
        {
            Data.Fcs.FcsRecordType.Weapon => WeaponGrade(tip.Level),
            Data.Fcs.FcsRecordType.Armour or Data.Fcs.FcsRecordType.Crossbow or Data.Fcs.FcsRecordType.LimbReplacement =>
                ArmourTooltip.GradeOf(tip.Level),
            _ => null,
        };
    }

    /// <summary>
    /// Whether the item cell registered under <paramref name="itemKey"/> is a map whose locations are already known or a blueprint whose research
    /// is already known.
    /// </summary>
    internal bool ItemAlreadyKnown(string itemKey)
    {
        if (!ItemTips.TryGetValue(itemKey, out var tip)) return false;

        var record = ItemRecordOf?.Invoke(tip.Record);
        if (record?.Type == Data.Fcs.FcsRecordType.MapItem)
            return tip.MapNote == "[Location already known]" || player.WorldMap.MapItemTowns?.Invoke(tip.Record) is { Count: 0 };

        if (tip.Company.Length > 0 && ItemRecordOf?.Invoke(tip.Company) is { Type: Data.Fcs.FcsRecordType.Research } research)
            return player.Session.CurrentSnapshot.Research.Known.Contains(research.StringId);

        return false;
    }

    /// <summary>
    /// An armour line (<see cref="ArmourTooltip"/>, docs/game/ui-screens.md "Item tooltip") as a tooltip row: a statistic's or effect's label in the
    /// title colour, a grade in its grade's colour, an effect's value in the bad colour below neutral and the good colour above.
    /// </summary>
    internal static TooltipLine ArmourRow(ArmourTooltip.Line line)
    {
        TooltipLine row = line.Kind switch
        {
            ArmourTooltip.LineKind.Grade => new(line.Label, "", GradeTone(line.Grade)),
            ArmourTooltip.LineKind.Stat => new(line.Label, line.Value, TooltipTone.Title, TooltipTone.Ink),
            ArmourTooltip.LineKind.Effect => new(line.Label, line.Value, TooltipTone.Title, line.Grade < 0 ? TooltipTone.Bad : TooltipTone.Good),
            _ => new(line.Label, line.Value, TooltipTone.Main, TooltipTone.Main),
        };
        if (line.Amount is not { } amount) return row;

        return row with { Amount = TooltipAmount.One(amount, line.AmountDecimals, line.AmountSuffix) };
    }

    #endregion
}
