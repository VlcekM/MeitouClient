using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// A rendered crafting preview and its UV region inside the GPU texture.
/// </summary>
internal readonly record struct CraftPreviewImage(SampledTexture Texture, int Width, int Height, Vector4 Uv);

/// <summary>
/// The item cells of the inventory, trader and machine grids: an item's icon (its name until that loads), quantity and charge.
/// </summary>
sealed class ItemCells(PlayerInterface player)
{
    /// <summary>
    /// The item icon source; null: names only.
    /// </summary>
    internal ItemIcons? ItemIcons;

    /// <summary>
    /// Gets the output's world image or clears its preview request on null.
    /// </summary>
    internal Func<InventoryItemView?, CraftPreviewImage?>? CraftPreview;

    /// <summary>
    /// The source of the item icons the inventory and trader grids draw (null: only names).
    /// </summary>
    public void SetItemIcons(ItemIcons? icons) => ItemIcons = icons;

    /// <summary>
    /// Item icon files the interface asked for that are not on the GPU yet (for pictures that wait for them).
    /// </summary>
    public int PendingIconFiles => player.UiTextures?.PendingIconFiles ?? 0;

    /// <summary>
    /// The records' names with the item icons the renderer is drawing (<see cref="UiTextureStore.RenderedIcons"/>): the host connects it to the
    /// character renderer.
    /// </summary>
    public void SetRenderedIcons(Func<string, (Rendering.Gpu.GpuTexture Texture, Rendering.Gpu.SampledTexture Sampled)?>? lookup)
    {
        if (player.UiTextures is not null) player.UiTextures.RenderedIcons = lookup;
    }

    /// <summary>
    /// Resolves an item's icon to its <c>ImageBox</c> properties and texture pixel size once loaded or rendered; null while pending or unavailable.
    /// </summary>
    internal (Dictionary<string, string> Image, int Width, int Height)? TryResolveIcon(string record, string material, string colour = "",
        bool playerFaction = false, bool? dyeEnabled = null)
    {
        if (ItemIcons?.Choose(record, material, colour, playerFaction, dyeEnabled) is not { } choice || player.UiTextures is not { } textures)
            return null;

        if (choice is { Source: ItemIconSource.File, File: { } file } && textures.TryGetIconSampled(file, null) is { } fileTex)
            return (new() { ["ImageTexture"] = UiPainter.IconTexture(file) }, fileTex.Width, fileTex.Height);

        if (choice.Source == ItemIconSource.Render
            && UiPainter.RenderedIconTexture(record, material, choice.Colour) is { } rendered
            && textures.TryGetIconSampled(null, rendered) is { } renderedTex)
            return (new() { ["ImageTexture"] = rendered, ["ImageFlipV"] = "true" }, renderedTex.Width, renderedTex.Height);

        return null;
    }

    /// <summary>
    /// An item icon filling <paramref name="area"/> with its quantity in the corner, or a name while the icon loads. <paramref name="tip"/> is what
    /// its hover tooltip lists (the name only when null). The transparent text control handles picking and carries <paramref name="property"/>;
    /// <paramref name="colour"/> is the item's <c>color sid</c>. <paramref name="rotated"/>: the item lies turned a quarter, <paramref name="area"/>
    /// being its turned footprint (<see cref="Meitou.Simulation.Items.ItemInstance.Rotated"/>). <paramref name="tipAtPointer"/>: its tooltip goes at
    /// the pointer rather than beside the window (<see cref="TooltipRuntime.PointerAnchor"/>).
    /// </summary>
    internal void AddItemCell(List<UiControl> controls, string name, UiRect area, string record, string material, string itemName, int quantity,
        TooltipRuntime.ItemTip? tip, string property, int index, UiRect? clip, bool pickable = true, float? charge = null, string colour = "",
        bool rotated = false, bool tipAtPointer = false, string tags = "", bool playerFaction = false, bool? dyeEnabled = null)
    {
        player.TooltipRuntime.ItemTips[name] = tip ?? TooltipRuntime.ItemTip.NameOnly(record, material, itemName, quantity) with { Tags = tags };
        string count = quantity > 1 ? quantity.ToString(CultureInfo.InvariantCulture) : "";
        var image = TryResolveIcon(record, material, colour, playerFaction, dyeEnabled)?.Image;

        bool shown = image is not null;
        controls.Add(new($"{name}-background", "Widget", Background(area), "", "", "", true,
            new Dictionary<string, string>(), BackgroundColour, Pickable: false, Clip: clip));
        if (shown)
        {
            if (rotated) image!["ImageAngle"] = QuarterTurn;
            var box = rotated ? Upright(area) : area;
            controls.Add(new($"{name}-icon", "ImageBox", box, "", "", "", true, image!, System.Numerics.Vector4.Zero, Pickable: false, Clip: clip));
        }

        if (charge is { } fill)
            AddCharge(controls, name, area, fill, clip);

        string caption = shown ? count : player.ShownItemName(record, itemName, tip?.Tags ?? tags) + (count.Length > 0 ? " x" + count : "");
        var properties = new Dictionary<string, string>
        {
            ["WordWrap"] = "true",
            ["TextAlign"] = shown ? "Right Bottom" : "Center",
            ["FontName"] = "Kenshi_StandardFont_Medium",
            [TooltipRuntime.ItemTipKey] = name,
            [property] = index.ToString(CultureInfo.InvariantCulture),
        };
        if (tipAtPointer) properties[TooltipRuntime.PointerAnchor] = "true";
        controls.Add(new(name, "TextBox", area, caption, "", "", true, properties, System.Numerics.Vector4.Zero,
            TextColour: System.Numerics.Vector4.One, Pickable: pickable, TextScale: 0.9f * player.UiScale, Clip: clip));
    }

    /// <summary>
    /// <c>Kenshi_InventoryItem.layout</c>'s <c>Background</c>: a <c>WhiteSkin</c> of colour 0 0 0 at alpha 0.5.
    /// </summary>
    static readonly System.Numerics.Vector4 BackgroundColour = new(0, 0, 0, 0.5f);

    /// <summary>
    /// The item's dark ground: <paramref name="area"/> less one layout pixel on each side, as the layout's <c>Background</c> (1 1 23 23 of the
    /// 25 x 25 root, stretched with it).
    /// </summary>
    UiRect Background(UiRect area)
    {
        float inset = player.UiScale;
        return new(area.X + inset, area.Y + inset, Math.Max(0, area.Width - 2 * inset), Math.Max(0, area.Height - 2 * inset));
    }

    /// <summary>
    /// A quarter turn clockwise as an <c>ImageAngle</c> (radians).
    /// </summary>
    static readonly string QuarterTurn = (MathF.PI / 2).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The box of a turned item's icon before its turn: <paramref name="area"/>'s sides swapped about its centre, so the picture turned a quarter
    /// (<c>ImageAngle</c> turns about the box's centre) fills <paramref name="area"/>.
    /// </summary>
    static UiRect Upright(UiRect area) =>
        new(area.X + (area.Width - area.Height) / 2, area.Y + (area.Height - area.Width) / 2, area.Height, area.Width);

    /// <summary>
    /// A white line over a black track along the cell's bottom edge, as long as what is left (the vanilla inventory and trader screenshots show it
    /// under food stacks).
    /// </summary>
    void AddCharge(List<UiControl> controls, string name, UiRect area, float fill, UiRect? clip)
    {
        float height = Math.Max(3, player.UiScale * 3);
        float inset = 1;
        float width = Math.Max(0, area.Width - 2 * inset);
        float top = area.Y + area.Height - inset - height;
        controls.Add(new($"{name}-charge-track", "Widget", new(area.X + inset, top, width, height), "", "", "", true,
            new Dictionary<string, string>(), new(0, 0, 0, 1), Pickable: false, Clip: clip));
        controls.Add(new($"{name}-charge", "Widget", new(area.X + inset, top, width * Math.Clamp(fill, 0, 1), height), "", "", "", true,
            new Dictionary<string, string>(), System.Numerics.Vector4.One, Pickable: false, Clip: clip));
    }
}