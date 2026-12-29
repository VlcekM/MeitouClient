using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// Loose items under the pointer (docs/simulation.md "Ground items"): a right click on one sends the nearest selected character to pick it up
/// (pointer <c>pick_item</c>). The one under the pointer shows its name label, and while the Highlight key is held each one near the focus does
/// (docs/game/ui-input.md "Ground item labels"); a label shown with Highlight picks like its item, the hovered item's only for the left button.
/// </summary>
sealed class GroundItemPicks(PlayerInterface player)
{
    #region Host hooks

    /// <summary>
    /// What the ray meets of a ground item where it is drawn: its triangles in its own space, its place and turn (the host sets it; null: no item is
    /// picked but by its label).
    /// </summary>
    public Func<Simulation.Items.GroundItemSnapshot,
        (IReadOnlyList<(Vector3[] Vertices, int[] Indices)> Mesh, Vector3 At, Quaternion Rotation)?>? GroundItemShape { get; set; }

    /// <summary>
    /// Whether a ground item is not drawn, being above the shown floor of its building (the host sets it; null: none): it has no label and is not
    /// picked.
    /// </summary>
    public Func<int, bool>? GroundItemHidden { get; set; }

    /// <summary>
    /// Whether an ITEM record is an artifact (its <c>artifact</c> field); the host sets it.
    /// </summary>
    public Func<string, bool>? ArtifactOf { get; set; }

    /// <summary>
    /// The camera's focus while the Highlight key is held (the host sets it; null otherwise): the item labels show round it.
    /// </summary>
    public Vector3? HighlightFocus;

    /// <summary>
    /// The frame is a saved picture, which shows no label. Only the Vulkan host sets it: on Metal such a picture keeps the hovered item's.
    /// </summary>
    public bool SavedPicture;

    #endregion

    #region Picking

    /// <summary>
    /// Each collision shape's bounding sphere in its own space, by the shape (the host keeps one per record): the cheap test before its triangles.
    /// </summary>
    readonly Dictionary<IReadOnlyList<(Vector3[] Vertices, int[] Indices)>, (Vector3 Centre, float Radius)> _shapeSpheres =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// How far (X/Z) a ground item's shape reaches from its position, by record, gift wrapping and whether it fell (what chooses its shape:
    /// GroundItemSync.GroundShape), from the first such item whose shape was read: the cull before the shape. The shape is drawn at the item's X/Z
    /// (only its height is placed), so a ray that passes farther in X/Z cannot meet it.
    /// </summary>
    readonly Dictionary<(string Record, bool Fell, bool Gift), float> _shapeReach = [];

    /// <summary>
    /// The nearest item shape on the shared pointer ray. The order and hover can ask separately, including when a character is in the way.
    /// </summary>
    (int Scope, Vector2 Pixel, (int Id, float T)? Hit) _itemRay;

    /// <summary>
    /// The distance of an item picked by its kept name (<see cref="KeptNameAt"/>): beyond anything the ray meets.
    /// </summary>
    const float KeptNameReach = 1e30f;

    /// <summary>
    /// The ground item whose Highlight label is under the pixel, else the nearest the ray meets, else the hovered one whose name is there: that name
    /// leaves the right click to whatever lies behind it (engine choice: the original's label blocks the right button).
    /// </summary>
    internal int? PickGroundItem(Vector2 pixel) => PickGroundItemAt(pixel)?.Id;

    /// <summary>
    /// <see cref="PickGroundItem"/> with the ray distance: 0 for a Highlight label (it is drawn over everything), <see cref="KeptNameReach"/> for the
    /// hovered item's name.
    /// </summary>
    internal (int Id, float T)? PickGroundItemAt(Vector2 pixel)
    {
        if (HighlightLabelAt(pixel) is { } labelled) return (labelled, 0);
        if (NearestShapeAt(pixel) is { } met) return met;

        return KeptNameAt(pixel, covered: false) is { } kept ? (kept, KeptNameReach) : null;
    }

    /// <summary>
    /// The nearest ground item the ray through the pixel meets on its collision (<see cref="GroundItemShape"/>), as the original's pick hits an
    /// item's shapes, with the distance; one inside or behind a building seen from outside does not count.
    /// </summary>
    (int Id, float T)? NearestShapeAt(Vector2 pixel)
    {
        int scope = player.Picking.SharedScope;
        if (scope != 0 && _itemRay.Scope == scope && _itemRay.Pixel == pixel) return _itemRay.Hit;
        if (player.Ray(pixel) is not { } ray || GroundItemShape is not { } shapeOf) return null;

        // Only what the ray meets before the ground counts, as for buildings (WorldPicking.PickReach): an item behind a hill is not picked
        // through it, and the cull only walks the ray's part up to there.
        var (limit, _) = player.Picking.PickReach(ray.Origin, ray.Direction, float.MaxValue);
        (int, float)? best = null;
        float bestT = limit;
        foreach (var g in player.Session.CurrentSnapshot.GroundItems)
        {
            bool gift = Rendering.Overlays.ChristmasScene.Wrapped(g, player.Session);
            var reachKey = (g.Record, g.Fall is not null, gift);
            if (_shapeReach.TryGetValue(reachKey, out float reach) && !WorldPicking.RayPassesXz(ray, g.Position, reach, limit)) continue;
            if (GroundItemHidden?.Invoke(g.Id) == true) continue;
            if (shapeOf(g) is not { } shape) continue;

            _shapeReach.TryAdd(reachKey, ShapeReach(shape.Mesh));
            if (!RayNears(ray, shape.Mesh, shape.At, shape.Rotation)) continue;
            if (WorldPicking.RayMesh(ray, shape.Mesh, shape.At, shape.Rotation) is not { } t) continue;
            if (!(t < bestT) || player.Obscured(ray, t)) continue;

            (best, bestT) = ((g.Id, t), t);
        }

        if (scope != 0) _itemRay = (scope, pixel, best);
        return best;
    }

    /// <summary>
    /// Whether the ray passes through the bounding sphere of the shape put at <paramref name="at"/> turned by <paramref name="rotation"/> (a hit on
    /// its triangles is inside it).
    /// </summary>
    internal bool RayNears((Vector3 Origin, Vector3 Direction) ray, IReadOnlyList<(Vector3[] Vertices, int[] Indices)> mesh, Vector3 at,
        Quaternion rotation)
    {
        var sphere = ShapeSphere(mesh);
        var toCentre = ShapeMiddle(mesh, at, rotation) - ray.Origin;
        // The ray's nearest point to the centre, not behind its origin.
        float along = MathF.Max(Vector3.Dot(toCentre, ray.Direction) / ray.Direction.LengthSquared(), 0);
        return (toCentre - ray.Direction * along).LengthSquared() <= sphere.Radius * sphere.Radius;
    }

    /// <summary>
    /// The middle of the shape's box when it is put at <paramref name="at"/> turned by <paramref name="rotation"/>.
    /// </summary>
    Vector3 ShapeMiddle(IReadOnlyList<(Vector3[] Vertices, int[] Indices)> mesh, Vector3 at, Quaternion rotation)
    {
        var q = rotation.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(rotation);
        return at + Vector3.Transform(ShapeSphere(mesh).Centre, q);
    }

    /// <summary>
    /// The shape's bounding sphere in its own space (<see cref="_shapeSpheres"/>), made once.
    /// </summary>
    (Vector3 Centre, float Radius) ShapeSphere(IReadOnlyList<(Vector3[] Vertices, int[] Indices)> mesh)
    {
        if (_shapeSpheres.TryGetValue(mesh, out var sphere)) return sphere;

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var (vertices, _) in mesh)
        {
            foreach (var v in vertices)
            {
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
        }

        float reach = 0;
        foreach (var (vertices, _) in mesh)
        {
            foreach (var v in vertices) reach = MathF.Max(reach, Vector3.Distance(v, (min + max) / 2));
        }

        return _shapeSpheres[mesh] = ((min + max) / 2, reach * 1.001f + 1e-3f);   // widened a little for rounding
    }

    /// <summary>
    /// How far the shape reaches from its own origin, however it is turned: its bounding sphere's centre distance plus radius.
    /// </summary>
    internal float ShapeReach(IReadOnlyList<(Vector3[] Vertices, int[] Indices)> mesh)
    {
        var sphere = ShapeSphere(mesh);
        return sphere.Centre.Length() + sphere.Radius;
    }

    /// <summary>
    /// A right click on a ground item, with a selection (true): the pick-up order at once. A plain item has no inventory, so the original adds no
    /// verb and a held press shows no menu; a bag's held press shows Pick Up / Steal and Loot (<c>FUN_1407a6bc0</c> adds 3 and 26 only for an item
    /// with an inventory; docs/game/ui-input.md "Ground item labels").
    /// </summary>
    internal bool GroundItemClick(Vector2 p)
    {
        if (player.SelectedIds().Count == 0 || PickGroundItem(p) is not { } item) return false;

        bool alt = player.AltHeld;
        void PickUp() => player.Say(new Simulation.Items.PickUpItemOrder([], item) { Tick = player.Session.CommandTick, Alt = alt });
        if (!MenuPress(p, item, PickUp)) PickUp();
        return true;
    }

    /// <summary>
    /// A right press on ground item <paramref name="item"/> with a menu: a bag (<see cref="Simulation.Items.GroundItemSnapshot.HasInventory"/>) or
    /// one the code mods give rows for (<see cref="UiMenuTargetKind.GroundItem"/>). Held, the menu opens (<see cref="MenuRows"/>); released quickly,
    /// <paramref name="pickUp"/> runs as without it. False without a menu.
    /// </summary>
    bool MenuPress(Vector2 p, int item, Action pickUp)
    {
        var g = player.Session.CurrentSnapshot.GroundItems.FirstOrDefault(g => g.Id == item);
        if (g.Id != item) return false;   // ground item ids start at 1, so the default is none

        var target = new UiMenuTarget(UiMenuTargetKind.GroundItem, g.Name, g.Position) { GroundItem = g, Record = g.Record };
        if (!g.HasInventory && player.ModTargetVerbs(target) is not { Count: > 0 }) return false;

        var window = player.ContextMenuWindow;
        return window.ContextPressOn(p, at => window.Menu(LabelName(g), at, MenuRows(g, target, pickUp)), pickUp);
    }

    /// <summary>
    /// A ground item's menu rows: a bag's 3 Pick Up, or Steal when picking it up would be stealing it (the label of <c>FUN_14079b2d0</c>), and 26
    /// Loot (an item's 26 is never Inventory or Trade), which opens its contents as a container's (<see cref="Simulation.Items.GroundBags"/>); the
    /// menu's orders skip the quick click's Alt test (<c>FUN_1407fa650</c>), as a container's. A plain item's rows are Pick Up and the mods'.
    /// </summary>
    List<(string Caption, Action Give)> MenuRows(Simulation.Items.GroundItemSnapshot g, UiMenuTarget target, Action pickUp)
    {
        if (!g.HasInventory) return [("Pick Up", pickUp), .. player.ModTargetVerbs(target)];

        int id = g.Id;
        void Take() => player.Say(new Simulation.Items.PickUpItemOrder([], id) { Tick = player.Session.CommandTick, Alt = true });
        void Loot() => player.ContextMenuWindow.OpenContainer(Simulation.Items.GroundBags.Key(id), true);
        return [(Stealing(g) ? "Steal" : "Pick Up", Take), ("Loot", Loot), .. player.ModTargetVerbs(target)];
    }

    /// <summary>
    /// The ground item under <paramref name="pixel"/> belongs to another faction: its pointer is <c>steal</c> (<c>FUN_1407fc440</c>), and a right
    /// click without Alt only walks to it.
    /// </summary>
    internal bool StealsGroundItem(Vector2 pixel) => PickGroundItem(pixel) is { } id && StealsGroundItem(id);

    /// <summary>
    /// Ground item <paramref name="id"/> belongs to another faction (<see cref="StealsGroundItem(Vector2)"/>).
    /// </summary>
    internal bool StealsGroundItem(int id) =>
        player.Session.CurrentSnapshot.GroundItems.FirstOrDefault(g => g.Id == id) is { } g
        && Stealing(g);

    /// <summary>
    /// Picking the item up would be stealing it: its owner's faction (<see cref="Meitou.Simulation.Items.GroundItem.OwnedBy"/>) is not the player's.
    /// </summary>
    bool Stealing(Simulation.Items.GroundItemSnapshot g) => g.OwnedBy >= 0 && g.OwnedBy != player.Viewer.Faction;

    #endregion

    #region Labels

    /// <summary>
    /// The labels drawn last frame, front to back, for <see cref="PickGroundItem"/>.
    /// </summary>
    readonly List<(int Id, UiRect Rect)> _itemLabels = [];

    /// <summary>
    /// Each item name's text width as its label draws it, measured once for the text settings in <see cref="_labelWidthsFor"/>.
    /// </summary>
    readonly Dictionary<string, float> _labelWidths = [];

    /// <summary>
    /// The interface mode, minimum text pixels and font size option <see cref="_labelWidths"/> was measured at; a change empties it.
    /// </summary>
    (UiMode Mode, float Minimum, float FontSize) _labelWidthsFor;

    /// <summary>
    /// The names the labels show, in the order of the items labelled this frame (<see cref="AddItemLabels"/>), kept so each is resolved once.
    /// </summary>
    readonly List<string> _labelNames = [];

    /// <summary>
    /// The font resource a ground item's name is drawn in.
    /// </summary>
    const string ItemLabelFont = "Kenshi_StandardFont_Medium";

    /// <summary>
    /// The name's text scale: fixed, as the font resource sizes it (the window's height does not scale it).
    /// </summary>
    const float ItemLabelTextScale = 1;

    /// <summary>
    /// How far from the focus the held Highlight key labels ground items (engine choice; its character outlines reach the player's setting).
    /// </summary>
    const float LabelReach = 500;

    /// <summary>
    /// The ground item whose label took the left press, until the release.
    /// </summary>
    internal int? LabelPress;

    /// <summary>
    /// The screen area between the hovered item's name and the item (<see cref="GapBelow"/>); null while Highlight is held or no name is shown.
    /// </summary>
    UiRect? _hoverGap;

    /// <summary>
    /// The ground item whose name label is under the pixel, else null: the item a left click there picks up.
    /// </summary>
    internal int? LabelAt(Vector2 pixel)
    {
        if (!player.UiVisible) return null;   // the labels last drawn are kept

        foreach (var (id, rect) in _itemLabels)
        {
            if (rect.Contains(pixel.X, pixel.Y)) return id;
        }

        return null;
    }

    /// <summary>
    /// <see cref="LabelAt"/> for the labels the held Highlight key shows, which take the right button too.
    /// </summary>
    internal int? HighlightLabelAt(Vector2 pixel) => _hoverGap is null ? LabelAt(pixel) : null;

    /// <summary>
    /// The hovered item whose name stays shown with the pointer at <paramref name="pixel"/>: on the name itself, as the original's label with the
    /// mouse focus (<c>0x140165470</c>), or in the gap between it and the item, unless a character is met there (<paramref name="covered"/>). The
    /// gap is an engine choice: the original drops the name in it, or changes to an item behind it, so a slow pointer cannot reach a small item's.
    /// </summary>
    internal int? KeptNameAt(Vector2 pixel, bool covered)
    {
        if (_hoverGap is not { } gap) return null;
        if (LabelAt(pixel) is { } named) return named;

        return !covered && player.UiVisible && _itemLabels.Count > 0 && gap.Contains(pixel.X, pixel.Y) ? _itemLabels[0].Id : null;
    }

    /// <summary>
    /// The area under the name label <paramref name="rect"/> of <paramref name="item"/>, down to the middle of the item's shape on the screen and as
    /// wide as the shape, so the items beside it stay in reach; empty when the label reaches that far itself.
    /// </summary>
    UiRect GapBelow(Simulation.Items.GroundItemSnapshot item, UiRect rect)
    {
        if (GroundItemShape?.Invoke(item) is not { } shape) return default;

        var middle = ShapeMiddle(shape.Mesh, shape.At, shape.Rotation);
        var side = Vector3.Cross(middle - player.Eye, Vector3.UnitY);
        side = side.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(side);   // seen from straight above
        if (player.Project(middle) is not { } at || player.Project(middle + side * ShapeSphere(shape.Mesh).Radius) is not { } edge) return default;

        float half = Vector2.Distance(at, edge), bottom = rect.Y + rect.Height;
        return new UiRect(at.X - half, bottom, 2 * half, MathF.Max(at.Y - bottom, 0));
    }

    /// <summary>
    /// A left click released on an item's name label (<c>FUN_1401638f0</c>, the label's eventMouseButtonReleased handler, button Left only): the
    /// pick-up order for the selection, as the right click on the item. Another faction's item without Alt gives the "Hold down the ALT key to steal
    /// items" hint; the walk to it that the right click adds comes with it (engine choice: the original's label gives the hint alone).
    /// </summary>
    internal void LabelPickUp(int item)
    {
        if (player.SelectedIds().Count == 0) return;

        player.Say(new Simulation.Items.PickUpItemOrder([], item) { Tick = player.Session.CommandTick, Alt = player.AltHeld });
    }

    /// <summary>
    /// The name label over the ground item under the pointer (<see cref="PointerView.PointedItem"/>), and while the Highlight key is held over each
    /// one within <see cref="LabelReach"/> of the focus: the original's <c>Kenshi_ItemDropLabel</c> (<b>Verified</b>), a
    /// <c>Kenshi_GenericTextBoxFlatSmallSkin</c> 0.0259 of the screen high and fitted to the name, centred in
    /// Kenshi_StandardFont_Medium; plate and text in the item's <see cref="ItemLabelColour"/>, both green (<c>...Selected</c>,
    /// #66ff66) for the one the pointer picks, the plate red for a stolen one. Labels that would overlap the nearer one's are lifted above it, and
    /// hidden ones are skipped (engine choices).
    /// </summary>
    internal void AddItemLabels(List<UiControl> controls)
    {
        if (SavedPicture) return;   // the labels last drawn are kept for the pointer, which may be on one

        // Asked before the last frame's labels go: the pointer on the name keeps it (KeptNameAt).
        int? pointed = HighlightFocus is null ? player.PointerPanel.PointedItem : null;
        _hoverGap = null;
        _itemLabels.Clear();
        _labelNames.Clear();
        if (HighlightFocus is null && pointed is null || !player.CanMeasureUiText || player.CharacterEditor.EditorOpen) return;

        var near = HighlightFocus is { } focus ? NearLabelItems(focus) : PointedLabelItem(pointed!.Value);
        if (near.Count == 0) return;

        near.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        float height = player.Height * 0.0259259f;
        foreach (var (item, _, at) in near) PlaceLabel(item, at, height);
        if (HighlightFocus is null) _hoverGap = GapBelow(near[0].Item, _itemLabels[0].Rect);

        AddLabelControls(controls, near, pointed ?? PickGroundItem(player.Mouse));
    }

    /// <summary>
    /// Ground item <paramref name="id"/> as the only one to label; none when it is gone, hidden or out of the view.
    /// </summary>
    List<(Simulation.Items.GroundItemSnapshot Item, float Distance, Vector2 At)> PointedLabelItem(int id)
    {
        foreach (var g in player.Session.CurrentSnapshot.GroundItems)
        {
            if (g.Id != id) continue;
            if (g.Name.Length == 0 || GroundItemHidden?.Invoke(id) == true || player.Project(LabelPoint(g)) is not { } at) break;

            return [(g, 0, at)];
        }

        return [];
    }

    /// <summary>
    /// The point of a ground item its label stands over.
    /// </summary>
    static Vector3 LabelPoint(Simulation.Items.GroundItemSnapshot g) => g.Position + new Vector3(0, 0.5f, 0);

    /// <summary>
    /// Fits the label to its name and lifts it above any nearer label it would overlap.
    /// </summary>
    void PlaceLabel(Simulation.Items.GroundItemSnapshot item, Vector2 at, float height)
    {
        string label = LabelName(item);
        _labelNames.Add(label);
        float scale = player.UiScale;
        float width = MathF.Ceiling(LabelTextWidth(label)) + 20 * 50f / 72f * scale;
        var rect = new UiRect(at.X - width / 2, at.Y - 6 * scale - height, width, height);

        for (bool moved = true; moved;)
        {
            moved = false;
            foreach (var (_, other) in _itemLabels)
            {
                if (rect.Intersect(other) is not { Width: > 0, Height: > 0 }) continue;

                rect = rect with { Y = other.Y - height - 1 };
                moved = true;
            }
        }

        _itemLabels.Add((item.Id, rect));
    }

    /// <summary>
    /// The name a ground item's label shows: the mods' item names (<see cref="PlayerInterface.ShownItemName"/>), else the item's.
    /// </summary>
    string LabelName(Simulation.Items.GroundItemSnapshot g) => player.ShownItemName(g.Record, g.Name, g.Tags ?? "");

    /// <summary>
    /// <paramref name="name"/>'s width as its label draws it: <see cref="ItemLabelFont"/> at <see cref="ItemLabelTextScale"/>, which a locale can map
    /// to a face other than the standard one (Chinese names measured in the standard face were cut to a few characters and "...", #1288).
    /// </summary>
    float LabelTextWidth(string name)
    {
        var settings = (player.UiMode, player.StandardPixels, player.FontSize);
        if (_labelWidthsFor != settings || _labelWidths.Count > 256)
        {
            _labelWidths.Clear();
            _labelWidthsFor = settings;
        }

        if (!_labelWidths.TryGetValue(name, out float width))
        {
            width = player.MeasureUiText(ItemLabelFont, name, 0, player.StandardPixels, ItemLabelTextScale)!.Value.Width;
            _labelWidths[name] = width;
        }

        return width;
    }

    /// <summary>
    /// The ground items a label may show for: named, not hidden, within the highlight radius of the focus, and in the view and not behind a building.
    /// </summary>
    List<(Simulation.Items.GroundItemSnapshot Item, float Distance, Vector2 At)> NearLabelItems(Vector3 focus)
    {
        var near = new List<(Simulation.Items.GroundItemSnapshot Item, float Distance, Vector2 At)>();
        foreach (var g in player.Session.CurrentSnapshot.GroundItems)
        {
            if (g.Name.Length == 0 || GroundItemHidden?.Invoke(g.Id) == true) continue;
            if (Vector3.DistanceSquared(focus, g.Position) > LabelReach * LabelReach) continue;

            var middle = LabelPoint(g);
            if (player.Project(middle) is not { } at || player.Ray(at) is not { } ray) continue;

            float distance = Vector3.Distance(ray.Origin, middle);
            if (!player.Hidden(ray, distance)) near.Add((g, distance, at));
        }

        return near;
    }

    /// <summary>
    /// Adds the plate and the text of each placed label, drawn far to near so the nearer labels lie on top; <paramref name="hovered"/> is the item
    /// the pointer picks.
    /// </summary>
    void AddLabelControls(List<UiControl> controls, List<(Simulation.Items.GroundItemSnapshot Item, float Distance, Vector2 At)> near, int? hovered)
    {
        // Drawn far to near so the nearer labels lie on top.
        for (int i = _itemLabels.Count - 1; i >= 0; i--)
        {
            var (id, rect) = _itemLabels[i];
            bool stealing = Stealing(near[i].Item);
            string item = ItemLabelColour(near[i].Item);
            string selected = stealing ? "1 0.4 0.4" : "0.4 1 0.4";
            string back = stealing ? "1 0.4 0.4" : id == hovered ? selected : item;
            string text = id == hovered ? selected : item;
            controls.Add(new($"itemlabel-{i}", "Widget", rect, "", "", "Kenshi_GenericTextBoxFlatSmallSkin", true,
                new Dictionary<string, string> { ["Colour"] = back }, Vector4.Zero, Pickable: false));
            var font = new Dictionary<string, string>
            {
                ["FontName"] = ItemLabelFont,
                ["TextAlign"] = "Center",
                ["TextColour"] = text,
            };
            controls.Add(new($"itemlabel-text-{i}", "TextBox", rect, _labelNames[i], "", "", true, font, Vector4.Zero, Pickable: false,
                TextScale: ItemLabelTextScale));
        }
    }

    /// <summary>
    /// A label's own colour (docs/game/ui-input.md "Ground item labels"): a plain ITEM's <c>ItemArtifact</c> or <c>ItemStandard</c>; a weapon,
    /// armour, backpack, nest item, map item, crossbow or limb its <c>ItemGrade</c> by its
    /// <see cref="Meitou.Simulation.Items.ItemInstance.GearLevel"/> below 16/36/51/66/81 (grades 4 and 5 share the yellow); anything else
    /// <c>DropItemLabelBackDefault</c>.
    /// </summary>
    string ItemLabelColour(Simulation.Items.GroundItemSnapshot g)
    {
        int level = Simulation.Items.ItemInstance.GearLevelOf(g.Type, g.Level);
        return g.Type switch
        {
            FcsRecordType.Item => TooltipRuntime.TipHex(ArtifactOf?.Invoke(g.Record) == true ? "0dfceb" : "e0cccc"),
            FcsRecordType.Weapon or FcsRecordType.Armour or FcsRecordType.Container or FcsRecordType.NestItem or FcsRecordType.MapItem
                or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement => TooltipRuntime.TipHex(GradeHex(level)),
            _ => "1 1 1",
        };
    }

    /// <summary>
    /// The <c>ItemGrade</c> colour of a gear level: below 16/36/51/66, else the yellow grades 4 and 5 share.
    /// </summary>
    static string GradeHex(int level) => level < 16 ? "666666" : level < 36 ? "d9ccbf" : level < 51 ? "4099b3" : level < 66 ? "66fc80" : "fceb0d";

    #endregion
}