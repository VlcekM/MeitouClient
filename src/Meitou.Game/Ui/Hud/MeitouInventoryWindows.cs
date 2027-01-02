using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI renderer for the Inventory &amp; Container window family (<c>inventory</c>, pinned inventories, <c>bag</c>, pinned bags,
/// <c>limbs</c>, <c>loot</c>, <c>loot-bag</c>, <c>trader</c>, and machine/storage windows <c>storage</c>/<c>bench</c>/<c>building</c>).
/// Renders the exact arranged <see cref="MyGuiScreenHost.LastFrame"/> geometry onto <see cref="KitCanvas"/> so the classic Kenshi slot layout,
/// pinning, dragging, item lifting, stack splitting, rotation, right-click quick move, mod slots, and tooltips stay 100% identical while every
/// surface uses Meitou's rust plates, worn parchment headers &amp; summary ledgers, recessed iron cell-grid wells, and forged buttons.
/// </summary>
internal sealed class MeitouInventoryWindows
{
    #region Screen Identification

    /// <summary>
    /// Returns whether <paramref name="screenId"/> belongs to the inventory/container family rendered natively by this class in Meitou UI mode.
    /// </summary>
    public static bool HandlesScreen(string screenId)
    {
        string kind = InventoryWindows.ScreenKind(screenId);
        return kind is "inventory" or "bag" or "limbs" or "loot" or "loot-bag" or "trader" or "storage" or "bench" or "building";
    }

    #endregion

    #region Entry Point

    /// <summary>
    /// Renders all open inventory and container windows from <see cref="MyGuiScreenHost.LastFrame"/> in their exact Z-order onto
    /// <paramref name="canvas"/>; returns <see langword="true"/> if at least one window was drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float baseScale, bool darkSlots = false, bool qualityBorders = false)
    {
        if (HudComposer.HardHidden(player)) return false;

        var frames = player.FaithfulScreens.LastFrame;
        if (frames.Count == 0) return false;

        float prevScale = canvas.Scale;
        canvas.Scale = baseScale;

        bool drewAny = false;
        // A popup mod overlay is painted over these windows (PlayerInterface.AddPopupOverlays): nothing under it shows the pointer's hover.
        var ptr = player.PointerOverPopupOverlay ? new Vector2(-1e6f) : player.Mouse;
        var topHit = player.PointerOverPopupOverlay ? null : player.FaithfulScreens.HitTest(ptr);
        for (int i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            if (!HandlesScreen(frame.Id) || frame.Controls.Count == 0) continue;

            string? hoveredItem = topHit is { Screen: var hitScreen, Control: var hitCtrl }
                && hitScreen == frame.Id
                && hitCtrl.Properties.TryGetValue(TooltipRuntime.ItemTipKey, out string? tipKey)
                ? tipKey
                : null;
            DrawScreen(canvas, player, frame.Id, frame.Controls, ptr, baseScale, darkSlots, qualityBorders, hoveredItem);
            drewAny = true;
        }

        canvas.Scale = prevScale;
        return drewAny;
    }

    #endregion

    #region Screen Rendering

    /// <summary>
    /// Renders one arranged inventory/container screen from its <paramref name="controls"/> using <see cref="KitCanvas"/>.
    /// </summary>
    static void DrawScreen(KitCanvas canvas, PlayerInterface player, string screenId, IReadOnlyList<UiControl> controls, Vector2 ptr, float s,
        bool darkSlots, bool qualityBorders, string? hoveredItem)
    {
        var win = controls.FirstOrDefault(c => c.Type == "Window");
        if (win is null) return;

        canvas.Input.CoverWith(controls);
        var winR = win.Bounds;
        var captionCtrl = controls.FirstOrDefault(c => c.Properties.GetValueOrDefault("TemplatePart") == "Caption");
        var clientCtrl = controls.FirstOrDefault(c => c.Properties.GetValueOrDefault("TemplatePart") == "Client");

        // 1. Unified Meitou rust plate for the entire window, with the worn-parchment header folded inside its top band.
        float captionH = captionCtrl is not null && captionCtrl.Bounds.Height > 8f
            ? captionCtrl.Bounds.Height
            : clientCtrl is not null ? MathF.Max(24f * s, clientCtrl.Bounds.Y - winR.Y) : 28f * s;

        float inset = 4f * s;
        var headR = new UiRect(winR.X + inset, winR.Y + inset, MathF.Max(20f, winR.Width - inset * 2f), MathF.Max(20f * s, captionH - inset));

        canvas.Plate(winR, 4f, tileOffset: new Vector2(winR.X * 0.25f, winR.Y * 0.25f), rimAlpha: 0.42f);
        // Vanilla-inspired double metallic inner bevel around the window body.
        var innerFrameR = new UiRect(winR.X + 2f, winR.Y + 2f, MathF.Max(4f, winR.Width - 4f), MathF.Max(4f, winR.Height - 4f));
        canvas.Renderer.Rect(innerFrameR, Vector4.Zero, 3f * s, canvas.Tokens.PlateRim with { W = 0.28f }, 1f);
        canvas.PaperCard(headR, 3f, dropShadow: false);
        float titleEnd = player.Wardrobe.DrawNative(player, canvas, screenId, winR, controls);
        DrawParchmentHeader(canvas, win, captionCtrl, headR, controls, ptr, s, titleEnd);
        canvas.Rule(winR.X + inset, headR.Y + headR.Height + 2f * s, MathF.Max(10f, winR.Width - inset * 2f), soft: false);

        // Track drawn parchment card bounds (such as datapanel summary / money box) so text inside them uses crisp dark ink.
        var paperRects = new List<UiRect>(4);
        var slotGrids = new List<(UiRect Bounds, float CellW, float CellH)>(4);
        var progressBars = CollectProgressBars(controls);
        var textures = player.UiTextures;
        bool mouseDown = canvas.Input.LeftDown;
        var heldLimb = string.Equals(InventoryWindows.ScreenKind(screenId), "limbs", StringComparison.Ordinal)
            && player.InventoryWindows.Held is { Type: Data.Fcs.FcsRecordType.LimbReplacement } dragged
            ? dragged
            : null;
        var limbWearer = heldLimb is not null ? player.InventoryWindows.WindowCharacter(screenId) : null;
        List<(UiRect Bounds, UiRect? Clip)>? incompatibleLimbSlots = null;

        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (c.Type == "Window" || IsWindowChrome(c)) continue;
            if (progressBars is not null && IsProgressBarPart(c, progressBars)) continue;
            if (MeitouPanelHelpers.TooSmall(c)) continue;
            if (MeitouPanelHelpers.ClippedAway(c)) continue;

            // Clip to the control's clip rect when set
            bool pushedClip = false;
            if (c.Clip is { } clip)
            {
                canvas.Renderer.PushClip(clip);
                pushedClip = true;
            }

            if (IsParchmentSurface(c))
            {
                canvas.PaperCard(c.Bounds, 4f, dropShadow: false);
                paperRects.Add(c.Bounds);
                if (!string.IsNullOrEmpty(c.Caption))
                    DrawAlignedText(canvas, c, paperInk: true, s);
            }
            else if (IsInventorySlot(c))
            {
                DrawInventorySlot(canvas, c, s, darkSlots);
                if (TryParseTileSize(c.Properties, out float cw, out float ch) && cw >= 6f && ch >= 6f)
                    slotGrids.Add((c.Bounds, cw, ch));

                if (heldLimb is not null
                    && Simulation.Items.InventoryCommands.IsLimbSection(c.Name)
                    && !string.Equals(c.Properties.GetValueOrDefault("State"), "disabled", StringComparison.OrdinalIgnoreCase)
                    && !player.InventoryWindows.LimbSlotFits(heldLimb, limbWearer, c.Name))
                {
                    (incompatibleLimbSlots ??= new(3)).Add((c.Bounds, c.Clip));
                }
            }
            else if (IsItemBackground(c))
            {
                DrawItemBackground(canvas, player, c, hoveredItem, qualityBorders, s);
            }
            else if (IsItemIcon(c))
            {
                DrawItemIcon(canvas, player, textures, c, slotGrids, s);
            }
            else if (c.Name.EndsWith("-charge-track", StringComparison.Ordinal))
            {
                canvas.Renderer.Rect(c.Bounds, UiTokens.Rgba(8, 6, 5, 0.90f), 1f);
            }
            else if (c.Name.EndsWith("-charge", StringComparison.Ordinal))
            {
                canvas.Renderer.Rect(c.Bounds, canvas.Tokens.Good, 1f);
            }
            else if (c.Type == "ProgressBar" && progressBars is not null && progressBars.TryGetValue(c.Name, out float fraction))
            {
                canvas.ProgressBar(KitMotion.Id(0x4100u, i), c.Bounds, fraction, smooth: false);
            }
            else if (IsProgressBar(c))
            {
                DrawProgressBarControl(canvas, c, s);
            }
            else if (IsScrollPart(c))
            {
                DrawScrollPart(canvas, player, screenId, controls, paperRects, c, ptr, s);
            }
            else if (c.Type == "Button" && c.Name.StartsWith(InventoryLayout.SlotTogglePrefix, StringComparison.Ordinal))
            {
                DrawSlotVisibilityToggle(canvas, c, ptr, mouseDown, s);
            }
            else if (c.Type == "Button")
            {
                DrawForgedControlButton(canvas, c, ptr, mouseDown, s);
            }
            else if (c.Name == Building.SiteExpiry.ContainerBannerName)
            {
                DrawDecayBanner(canvas, c, s);
            }
            else if (c.Type is "TextBox" or "EditBox")
            {
                if (c.Background.W > 0.01f)
                    canvas.Renderer.Rect(c.Bounds, c.Background, 2f * s);

                if (!string.IsNullOrEmpty(c.Caption))
                {
                    bool onPaper = InsideAny(paperRects, c.Bounds);
                    DrawAlignedText(canvas, c, paperInk: onPaper, s);
                }
            }
            else if (c.Type == "ImageBox")
            {
                MeitouControlPainter.PaintImage(canvas, player.UiResources, textures, c, c.Bounds);
            }
            else if (c.Type == "Widget" && c.Background.W > 0.01f && string.IsNullOrEmpty(c.Skin))
            {
                canvas.Renderer.Rect(c.Bounds, c.Background, 2f * s);
            }

            if (pushedClip) canvas.Renderer.PopClip();
        }

        if (incompatibleLimbSlots is not null) DrawIncompatibleLimbOverlays(canvas, incompatibleLimbSlots, s);
    }

    /// <summary>
    /// Draws an amber decay warning banner attached beneath a decaying container or machine window, showing its tooltip on hover.
    /// </summary>
    static void DrawDecayBanner(KitCanvas canvas, UiControl c, float s)
    {
        var amber = UiTokens.Hex(0xe8b04b);
        var r = c.Bounds;
        canvas.Plate(r, 4f, dropShadow: true);
        canvas.Renderer.Rect(r, amber with { W = 0.14f }, 4f * s, amber with { W = 0.72f }, MathF.Max(1f, 1.2f * s));
        float px = 11.5f * s;
        string fitted = canvas.Renderer.FitText(c.Caption, MathF.Max(10f, r.Width - 14f * s), px);
        canvas.DrawCenteredText(fitted, r, px, UiTokens.Hex(0xf5cf7d));
        if (c.Properties.TryGetValue(UiTooltips.Text, out string? tip) && tip.Length > 0 && canvas.Input.Hovers(r))
            canvas.Input.SetTooltip(r, tip);
    }

    /// <summary>
    /// Draws a dark crimson tint and red border over open prosthetic slots that cannot accept the currently dragged limb, painted after the slot's
    /// item icon so occupied incompatible slots dim too.
    /// </summary>
    static void DrawIncompatibleLimbOverlays(KitCanvas canvas, List<(UiRect Bounds, UiRect? Clip)> slots, float s)
    {
        var veil = UiTokens.Rgba(78, 16, 14, 0.56f);
        var rim = canvas.Tokens.BadBright with { W = 0.72f };
        float rimW = MathF.Max(1f, 1.2f * s);

        foreach (var (bounds, clip) in slots)
        {
            if (clip is { } clipRect) canvas.Renderer.PushClip(clipRect);

            canvas.Renderer.Rect(bounds, veil, 2f * s, rim, rimW);

            if (clip is not null) canvas.Renderer.PopClip();
        }
    }

    /// <summary>
    /// Draws the worn-parchment window caption strip with dark ink title and forged Close / Pin caption buttons at their exact layout rects.
    /// </summary>
    static void DrawParchmentHeader(KitCanvas canvas, UiControl win, UiControl? captionCtrl, UiRect headR, IReadOnlyList<UiControl> controls,
        Vector2 ptr, float s, float titleEnd)
    {

        float rightLimit = Math.Min(titleEnd, headR.X + headR.Width - 8f * s);
        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            bool isClose = c.Action.StartsWith("mygui:close", StringComparison.Ordinal);
            bool isPin = c.Action.StartsWith("mygui:pin", StringComparison.Ordinal);
            if (!isClose && !isPin) continue;

            rightLimit = MathF.Min(rightLimit, c.Bounds.X - 6f * s);
            bool hov = c.Bounds.Contains(ptr.X, ptr.Y);
            bool pinned = isPin && c.Properties.GetValueOrDefault("StateSelected") == "true";
            DrawMiniForgedButton(canvas, c.Bounds, isClose ? "x" : "", isPin: isPin, selected: pinned, hovered: hov, danger: false, s);
        }

        string rawTitle = !string.IsNullOrEmpty(captionCtrl?.Caption) ? captionCtrl.Caption : win.Caption;
        float padX = 11f * s;
        float availW = MathF.Max(20f, rightLimit - (headR.X + padX));
        float px = Math.Clamp(headR.Height * 0.48f, 12f * s, 16f * s);
        string title = canvas.Renderer.FitText(rawTitle, availW, px, 0.5f * s, uppercase: true);
        float ty = headR.Y + (headR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(title, headR.X + padX, ty, px, canvas.Tokens.Secondary, 0.5f * s);
    }

    /// <summary>
    /// Draws a vanilla-styled equipment slot or inventory grid using <c>Kenshi_InventorySlotSkin</c> cell tiles from <see cref="MeitouAtlas"/>
    /// inside a recessed metallic frame, or the darker recessed grid style when <paramref name="darkSlots"/> is enabled.
    /// </summary>
    static void DrawInventorySlot(KitCanvas canvas, UiControl c, float s, bool darkSlots)
    {
        var r = c.Bounds;
        bool disabled = string.Equals(c.Properties.GetValueOrDefault("State"), "disabled", StringComparison.OrdinalIgnoreCase);

        canvas.Well(r, 2f);

        var atlas = canvas.Renderer.Atlas;
        bool hasDisabledSprite = disabled && atlas.InventorySlotDisabled.Valid
            && atlas.InventorySlotDisabled != atlas.InventorySlot;
        var slotSprite = hasDisabledSprite ? atlas.InventorySlotDisabled : atlas.InventorySlot;
        bool useSprite = !darkSlots && atlas.HasAtlas && slotSprite.Valid;

        if (TryParseTileSize(c.Properties, out float cw, out float ch) && cw >= 6f && ch >= 6f)
        {
            DrawTiledSlotGrid(canvas, r, c.Clip, cw, ch, slotSprite, useSprite, disabled, hasDisabledSprite, darkSlots, s);
        }
        else if (useSprite)
        {
            var tint = disabled && !hasDisabledSprite
                ? new Vector4(0.86f, 0.52f, 0.48f, 0.96f)
                : new Vector4(0.96f, 0.94f, 0.90f, 0.98f);
            canvas.Renderer.Sprite(slotSprite, r, tint);
        }

        // Crisp metallic outer border around every slot grid (warm rim on active slots, crimson on disabled slots).
        var outerRim = disabled ? canvas.Tokens.BadBright with { W = 0.58f }
            : canvas.Tokens.PlateRim with { W = darkSlots ? 0.34f : 0.48f };
        canvas.Renderer.Rect(r, Vector4.Zero, 2f * s, outerRim, 1f);

        if (disabled && (!useSprite || !hasDisabledSprite))
        {
            canvas.Renderer.Rect(r, UiTokens.Rgba(92, 24, 20, 0.36f), 2f * s);
            var xCol = canvas.Tokens.BadBright with { W = 0.36f };
            canvas.Renderer.Line(new Vector2(r.X + 4f, r.Y + 4f), new Vector2(r.X + r.Width - 4f, r.Y + r.Height - 4f), 1.1f * s, xCol);
            canvas.Renderer.Line(new Vector2(r.X + r.Width - 4f, r.Y + 4f), new Vector2(r.X + 4f, r.Y + r.Height - 4f), 1.1f * s, xCol);
        }
    }

    /// <summary>
    /// Draws the visible portion of a tiled inventory slot grid without clamping row or column counts (tall scrolled shop grids keep true cell
    /// proportions instead of stretching), culling tiles and lines outside <paramref name="clip"/>.
    /// </summary>
    static void DrawTiledSlotGrid(KitCanvas canvas, UiRect r, UiRect? clip, float cw, float ch, Rendering.Ui.MeitouAtlas.AtlasRegion slotSprite,
        bool useSprite, bool disabled, bool hasDisabledSprite, bool darkSlots, float s)
    {
        int cols = Math.Max(1, (int)MathF.Round(r.Width / cw));
        int rows = Math.Max(1, (int)MathF.Round(r.Height / ch));
        float cellW = r.Width / cols;
        float cellH = r.Height / rows;

        int colStart = 0, colEnd = cols, rowStart = 0, rowEnd = rows;
        if (clip is { } view)
        {
            colStart = Math.Clamp((int)MathF.Floor((view.X - r.X) / cellW), 0, cols);
            colEnd = Math.Clamp((int)MathF.Ceiling((view.X + view.Width - r.X) / cellW), 0, cols);
            rowStart = Math.Clamp((int)MathF.Floor((view.Y - r.Y) / cellH), 0, rows);
            rowEnd = Math.Clamp((int)MathF.Ceiling((view.Y + view.Height - r.Y) / cellH), 0, rows);
        }

        if (useSprite)
        {
            var tint = disabled && !hasDisabledSprite
                ? new Vector4(0.86f, 0.52f, 0.48f, 0.96f)
                : new Vector4(0.96f, 0.94f, 0.90f, 0.98f);
            for (int row = rowStart; row < rowEnd; row++)
            {
                float y = MathF.Round(r.Y + row * cellH);
                float yNext = MathF.Round(r.Y + (row + 1) * cellH);
                for (int col = colStart; col < colEnd; col++)
                {
                    float x = MathF.Round(r.X + col * cellW);
                    float xNext = MathF.Round(r.X + (col + 1) * cellW);
                    var cellR = new UiRect(x, y, MathF.Max(1f, xNext - x), MathF.Max(1f, yNext - y));
                    canvas.Renderer.Sprite(slotSprite, cellR, tint);
                }
            }

            return;
        }

        var gridCol = disabled ? canvas.Tokens.BadBright with { W = 0.28f } : canvas.Tokens.Main with { W = darkSlots ? 0.16f : 0.28f };
        float lineW = MathF.Max(1f, MathF.Round(0.9f * s));
        var visible = clip is { } c ? r.Intersect(c) : r;

        for (int col = Math.Max(1, colStart); col < colEnd; col++)
        {
            float x = MathF.Round(r.X + col * cellW);
            if (x > r.X && x < r.X + r.Width)
                canvas.Renderer.Rect(new UiRect(x, visible.Y + 1f, lineW, MathF.Max(0f, visible.Height - 2f)), gridCol);
        }

        for (int row = Math.Max(1, rowStart); row < rowEnd; row++)
        {
            float y = MathF.Round(r.Y + row * cellH);
            if (y > r.Y && y < r.Y + r.Height)
                canvas.Renderer.Rect(new UiRect(visible.X + 1f, y, MathF.Max(0f, visible.Width - 2f), lineW), gridCol);
        }
    }

    /// <summary>
    /// Draws a vanilla-style translucent black item background (<c>rgba(0, 0, 0, 0.50)</c>) with exact hover highlight matching the topmost
    /// pickable item control, plus an optional quality-colored border with a subtle inward fade when <paramref name="qualityBorders"/> is enabled.
    /// </summary>
    static void DrawItemBackground(KitCanvas canvas, PlayerInterface player, UiControl c, string? hoveredItem, bool qualityBorders, float s)
    {
        const string suffix = "-background";
        string itemKey = c.Name.Length > suffix.Length ? c.Name[..^suffix.Length] : "";
        bool hovered = hoveredItem is not null && string.Equals(itemKey, hoveredItem, StringComparison.Ordinal);

        var bg = new Vector4(0f, 0f, 0f, hovered ? 0.42f : 0.50f);
        int? grade = qualityBorders && itemKey.Length > 0 ? player.TooltipRuntime.ItemGrade(itemKey) : null;

        if (grade is { } g)
        {
            var col = ItemQualityColour(g);
            canvas.Renderer.Rect(c.Bounds, bg);

            // Slight inward fade along all four edges from the quality border.
            float step = MathF.Max(1.5f, MathF.Round(1.8f * s));
            float boost = hovered ? 1.35f : 1.0f;
            float[] alphas = [0.22f, 0.12f, 0.055f, 0.022f];
            for (int k = 0; k < alphas.Length; k++)
            {
                float inset = 1f + k * step;
                float w = c.Bounds.Width - inset * 2f;
                float h = c.Bounds.Height - inset * 2f;
                if (w <= 2f || h <= 2f) break;
                var stripR = new UiRect(c.Bounds.X + inset, c.Bounds.Y + inset, w, h);
                canvas.Renderer.Rect(stripR, Vector4.Zero, 0f, col with { W = MathF.Min(0.45f, alphas[k] * boost) }, step);
            }

            var borderCol = hovered ? Vector4.Lerp(col, Vector4.One, 0.25f) with { W = 0.95f } : col with { W = 0.78f };
            canvas.Renderer.Rect(c.Bounds, Vector4.Zero, 0f, borderCol, 1f);
            return;
        }

        if (hovered)
            canvas.Renderer.Rect(c.Bounds, bg, 0f, canvas.Tokens.PaperLight with { W = 0.65f }, 1f);
        else
            canvas.Renderer.Rect(c.Bounds, bg);
    }

    /// <summary>
    /// Maps a Kenshi item quality tier (<c>0..5</c>) to its <c>kenshi_colours.xml</c> grade hue (with a distinct rich amber-gold for Masterwork /
    /// Meitou).
    /// </summary>
    internal static Vector4 ItemQualityColour(int grade) => grade switch
    {
        0 => UiTokens.Hex(0x8c8c8c),
        1 => UiTokens.Hex(0xd9ccbf),
        2 => UiTokens.Hex(0x4099b3),
        3 => UiTokens.Hex(0x66fc80),
        4 => UiTokens.Hex(0xfceb0d),
        _ => UiTokens.Hex(0xffb428),
    };

    /// <summary>
    /// Draws a single item icon (supporting file icons, 3D rendered icons with <c>ImageFlipV</c>, and 90-degree rotated grid items). Blueprints
    /// overlay framed icons of the items they unlock (capped to the blueprint's inventory cell count and 1x1 slot each, arranged in a grid for
    /// multiple unlocks). Already-known maps and blueprints are desaturated and crossed out with an <c>X</c>.
    /// </summary>
    static void DrawItemIcon(KitCanvas canvas, PlayerInterface player, Rendering.Ui.UiTextureStore? textures, UiControl c,
        List<(UiRect Bounds, float CellW, float CellH)> slotGrids, float s)
    {
        if (textures is null || !c.Properties.TryGetValue("ImageTexture", out string? texName)) return;
        if (textures.TryGetTextureSampled(texName) is not { } tex) return;

        bool flipV = string.Equals(c.Properties.GetValueOrDefault("ImageFlipV"), "true", StringComparison.OrdinalIgnoreCase);
        float angle = c.Properties.TryGetValue("ImageAngle", out string? rawAngle)
            && float.TryParse(rawAngle, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
            ? parsed
            : 0f;

        const string suffix = "-icon";
        string itemKey = c.Name.Length > suffix.Length ? c.Name[..^suffix.Length] : "";
        bool alreadyKnown = itemKey.Length > 0 && player.TooltipRuntime.ItemAlreadyKnown(itemKey);

        var tint = alreadyKnown ? new Vector4(0.75f, 0.75f, 0.75f, 0.90f) : Vector4.One;
        canvas.Renderer.RotatedTexture(tex.Sampled, c.Bounds, new Vector4(0f, 0f, 1f, 1f), angle, tint, flipV,
            grayscale: alreadyKnown ? 1f : 0f);

        var box = MathF.Abs(angle) > 0.1f ? SwappedBox(c.Bounds) : c.Bounds;
        var unlocks = itemKey.Length > 0 ? player.TooltipRuntime.ItemUnlockPreviews(itemKey) : [];
        if (unlocks.Count > 0)
            DrawBlueprintUnlockIcons(canvas, player, unlocks, box, FindSlotSize(slotGrids, box), alreadyKnown, s);

        if (!alreadyKnown) return;

        DrawAlreadyKnownMark(canvas, box, s);
    }

    /// <summary>
    /// Draws framed mini-icons of the items unlocked by a blueprint over <paramref name="box"/>. Shows at most one icon per inventory cell the
    /// blueprint occupies, each frame sized to fit inside a 1x1 slot (<paramref name="slot"/>) and arranged in a centered grid.
    /// </summary>
    static void DrawBlueprintUnlockIcons(KitCanvas canvas, PlayerInterface player,
        IReadOnlyList<Simulation.Production.ResearchUnlockPreview> unlocks, UiRect box, (float CellW, float CellH) slot, bool alreadyKnown, float s)
    {
        int cellsX = Math.Max(1, (int)MathF.Round(box.Width / slot.CellW));
        int cellsY = Math.Max(1, (int)MathF.Round(box.Height / slot.CellH));
        int maxIcons = cellsX * cellsY;

        var ready = new List<(Simulation.Production.ResearchUnlockPreview Unlock, Rendering.Gpu.SampledTexture Sampled, int Width, int Height, bool FlipV)>(
            Math.Min(unlocks.Count, maxIcons));
        for (int i = 0; i < unlocks.Count && ready.Count < maxIcons; i++)
        {
            var unlock = unlocks[i];
            if (MeitouPanelHelpers.TryResolveUnlockIcon(player, unlock) is { } tex)
                ready.Add((unlock, tex.Sampled, tex.Width, tex.Height, tex.FlipV));
        }

        int count = ready.Count;
        if (count == 0) return;

        int cols = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(count)), 1, cellsX);
        if (cols * cellsY < count) cols = Math.Min(cellsX, (count + cellsY - 1) / cellsY);
        int rows = (count + cols - 1) / cols;

        bool multi = count > 1;
        float pad = MathF.Max(1f, MathF.Round((multi ? 1f : 2f) * s));
        float gap = MathF.Max(1f, MathF.Round(1f * s));
        float availW = MathF.Max(1f, box.Width - pad * 2f);
        float availH = MathF.Max(1f, box.Height - pad * 2f);

        float fitW = (availW - gap * (cols - 1)) / cols;
        float fitH = (availH - gap * (rows - 1)) / rows;
        float slotCap = MathF.Max(8f, MathF.Min(slot.CellW, slot.CellH) - 2f * s);
        float frame = MathF.Floor(MathF.Min(MathF.Min(fitW, fitH), slotCap));
        if (frame < 8f) return;

        float gridH = rows * frame + (rows - 1) * gap;
        float startY = MathF.Round(box.Y + (box.Height - gridH) * 0.5f);
        float radius = MathF.Max(1.5f, MathF.Round(2f * s));
        float inset = MathF.Max(1f, MathF.Round((multi ? 1.2f : 1.8f) * s));
        var bg = alreadyKnown ? UiTokens.Rgba(12, 10, 8, 0.78f) : UiTokens.Rgba(12, 10, 8, 0.88f);
        var defaultRim = alreadyKnown ? canvas.Tokens.GreyedBright with { W = 0.50f } : canvas.Tokens.PlateRim with { W = 0.72f };
        var iconTint = alreadyKnown ? new Vector4(0.75f, 0.75f, 0.75f, 0.88f) : Vector4.One;
        float gray = alreadyKnown ? 1f : 0f;

        for (int i = 0; i < count; i++)
        {
            var entry = ready[i];
            int row = i / cols;
            int col = i % cols;
            int rowItems = Math.Min(cols, count - row * cols);
            float rowW = rowItems * frame + (rowItems - 1) * gap;
            float rowX = MathF.Round(box.X + (box.Width - rowW) * 0.5f);

            var cellR = new UiRect(MathF.Round(rowX + col * (frame + gap)), MathF.Round(startY + row * (frame + gap)), frame, frame);
            var rim = !alreadyKnown && entry.Unlock.Grade is { } g ? ItemQualityColour(g) with { W = 0.78f } : defaultRim;
            canvas.Renderer.Rect(cellR, bg, radius, rim, 1f);

            var inner = new UiRect(cellR.X + inset, cellR.Y + inset, MathF.Max(1f, cellR.Width - inset * 2f),
                MathF.Max(1f, cellR.Height - inset * 2f));
            var fit = MeitouPanelHelpers.FitAspect(inner, entry.Width, entry.Height);
            canvas.Renderer.Texture(entry.Sampled, fit, new Vector4(0f, 0f, 1f, 1f), iconTint, radius: MathF.Max(0f, radius - 0.5f),
                flipV: entry.FlipV, grayscale: gray);
        }
    }

    /// <summary>
    /// Finds the 1x1 cell dimensions of the inventory grid containing the center of <paramref name="box"/>, falling back to <paramref name="box"/>
    /// itself (1x1 cell).
    /// </summary>
    static (float CellW, float CellH) FindSlotSize(List<(UiRect Bounds, float CellW, float CellH)> slotGrids, UiRect box)
    {
        float cx = box.X + box.Width * 0.5f;
        float cy = box.Y + box.Height * 0.5f;
        for (int i = slotGrids.Count - 1; i >= 0; i--)
        {
            if (slotGrids[i].Bounds.Contains(cx, cy)) return (slotGrids[i].CellW, slotGrids[i].CellH);
        }

        return (box.Width, box.Height);
    }

    /// <summary>
    /// Draws a shadowed diagonal <c>X</c> across <paramref name="r"/> to mark an already-known map or blueprint.
    /// </summary>
    static void DrawAlreadyKnownMark(KitCanvas canvas, UiRect r, float s)
    {
        float pad = MathF.Max(4f * s, MathF.Min(r.Width, r.Height) * 0.14f);
        var tl = new Vector2(r.X + pad, r.Y + pad);
        var br = new Vector2(r.X + r.Width - pad, r.Y + r.Height - pad);
        var tr = new Vector2(r.X + r.Width - pad, r.Y + pad);
        var bl = new Vector2(r.X + pad, r.Y + r.Height - pad);

        float thick = MathF.Max(2f, MathF.Round(2.6f * s));
        var shadow = new Vector4(0f, 0f, 0f, 0.65f);
        var ink = canvas.Tokens.BadBright with { W = 0.90f };

        canvas.Renderer.Line(tl, br, thick + 1.6f * s, shadow);
        canvas.Renderer.Line(tr, bl, thick + 1.6f * s, shadow);
        canvas.Renderer.Line(tl, br, thick, ink);
        canvas.Renderer.Line(tr, bl, thick, ink);
    }

    /// <summary>
    /// Returns <paramref name="r"/> with its width and height swapped around its center (undoing a 90-degree icon box turn).
    /// </summary>
    static UiRect SwappedBox(UiRect r) =>
        new(r.X + (r.Width - r.Height) * 0.5f, r.Y + (r.Height - r.Width) * 0.5f, r.Height, r.Width);

    /// <summary>
    /// Draws a forged 9-slice button for inventory/container controls (<c>OPEN BAG</c>, <c>LIMBS</c>, <c>ARRANGE</c>, <c>RESEARCH</c>,
    /// <c>QUEUE...</c>).
    /// </summary>
    static void DrawForgedControlButton(KitCanvas canvas, UiControl c, Vector2 ptr, bool mouseDown, float s)
    {
        bool disabled = !c.Enabled;
        bool hovered = !disabled && c.Bounds.Contains(ptr.X, ptr.Y);
        bool pressed = hovered && mouseDown;
        bool selected = c.Properties.GetValueOrDefault("StateSelected") == "true" || c.Properties.GetValueOrDefault("Checked") == "true";

        var drawR = pressed ? c.Bounds with { Y = c.Bounds.Y + 1f * s } : c.Bounds;
        float rad = canvas.Tokens.RadiusButton * s;
        float bright = disabled ? 0.52f : pressed || selected ? 0.94f : hovered ? 1.02f : 0.88f;
        var tint = new Vector4(bright, bright, bright, disabled ? 0.62f : 1f);
        var rim = selected || pressed
            ? canvas.Tokens.BrassLight with { W = 0.50f }
            : hovered ? canvas.Tokens.PaperLight with { W = 0.38f } : canvas.Tokens.PlateRim with { W = 0.32f };

        var atlas = canvas.Renderer.Atlas;
        var skin = pressed || selected ? atlas.ButtonPressed : atlas.ButtonRaised;
        if (atlas.HasAtlas && skin.Valid)
            canvas.Renderer.NineSlice(skin, drawR, 6f * s, 6f * s, rad, tint, rim, 1f, pressed ? 0f : 0.08f);
        else
            canvas.Renderer.Rect(drawR, canvas.Tokens.Plate with { W = disabled ? 0.55f : 0.94f }, rad, rim, 1f, 0.08f);

        if (!string.IsNullOrEmpty(c.Caption))
        {
            var textCol = disabled ? canvas.Tokens.GreyedBright with { W = 0.55f }
                : hovered || selected ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
            float px = Math.Clamp(drawR.Height * 0.44f, 10.5f * s, 13f * s);
            string fitted = canvas.Renderer.FitText(c.Caption, MathF.Max(8f, drawR.Width - 8f * s), px, 0.5f * s, uppercase: true);
            canvas.DrawCenteredText(fitted, drawR, px, textCol, 0.5f * s);
        }
    }

    /// <summary>
    /// Draws a compact, pixel-aligned corner eye/crossed-eye button for toggling per-character equipment slot visibility.
    /// </summary>
    static void DrawSlotVisibilityToggle(KitCanvas canvas, UiControl c, Vector2 ptr, bool mouseDown, float s)
    {
        float rx = MathF.Round(c.Bounds.X);
        float ry = MathF.Round(c.Bounds.Y);
        int rw = Math.Max(1, (int)MathF.Round(c.Bounds.Width));
        int rh = Math.Max(1, (int)MathF.Round(c.Bounds.Height));
        var r = new UiRect(rx, ry, rw, rh);
        bool hidden = string.Equals(c.Properties.GetValueOrDefault(InventoryLayout.SlotHiddenProp), "true", StringComparison.OrdinalIgnoreCase);
        bool hovered = r.Contains(ptr.X, ptr.Y);
        bool pressed = hovered && mouseDown;

        var bg = hidden
            ? (pressed ? UiTokens.Rgba(72, 34, 24, 0.92f) : hovered ? UiTokens.Rgba(92, 44, 32, 0.92f) : UiTokens.Rgba(62, 30, 22, 0.84f))
            : (pressed ? UiTokens.Rgba(34, 28, 22, 0.90f) : hovered ? UiTokens.Rgba(44, 36, 28, 0.88f) : UiTokens.Rgba(16, 13, 11, 0.56f));
        var rim = hidden
            ? (hovered ? canvas.Tokens.PaperLight with { W = 0.75f } : UiTokens.Hex(0xc86448) with { W = 0.72f })
            : (hovered ? canvas.Tokens.PaperLight with { W = 0.65f } : canvas.Tokens.Main with { W = 0.28f });
        float rad = MathF.Max(2f, MathF.Round(2.5f * s));
        canvas.Renderer.Rect(r, bg, rad, rim, 1f);

        if (c.Action.StartsWith(InventoryLayout.DyeAction, StringComparison.Ordinal))
        {
            DrawDyeDrop(canvas, r, hidden);
            return;
        }

        if (c.Action.StartsWith(InventoryLayout.HeadHairAction, StringComparison.Ordinal))
        {
            DrawHairToggleIcon(canvas, r, hidden, hovered, s);
            return;
        }

        int stroke = Math.Max(1, (int)MathF.Round(1.1f * s));
        int eyeW = SnapParity(rw * 0.62f, rw, 6);
        int eyeH = SnapParity(rh * 0.38f, rh, 4);
        int maxPupil = Math.Max(2, eyeH - stroke * 2 - 2);
        int pupil = SnapParity(MathF.Min(2.4f * s, maxPupil), rw, 2);
        var ink = hidden
            ? (hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main with { W = 0.75f })
            : (hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main with { W = 0.80f });

        // Pixel-aligned eye outline (rounded capsule) + centered pupil dot sharing the button's parity so all margins are whole pixels.
        var eyeR = new UiRect(rx + (rw - eyeW) / 2, ry + (rh - eyeH) / 2, eyeW, eyeH);
        canvas.Renderer.Rect(eyeR, Vector4.Zero, eyeH * 0.5f, ink, stroke);
        var pupilR = new UiRect(rx + (rw - pupil) / 2, ry + (rh - pupil) / 2, pupil, pupil);
        canvas.Renderer.Rect(pupilR, ink, pupil * 0.5f);

        if (hidden)
        {
            // Diagonal slash across the eye when the slot is hidden.
            float cx = rx + rw * 0.5f;
            float cy = ry + rh * 0.5f;
            float dx = MathF.Round(rw * 0.34f);
            float dy = MathF.Round(rh * 0.34f);
            var slashCol = hovered ? canvas.Tokens.PaperLight : UiTokens.Hex(0xe07050);
            canvas.Renderer.Line(new Vector2(cx - dx, cy + dy), new Vector2(cx + dx, cy - dy), MathF.Max(1.4f, MathF.Round(1.5f * s)), slashCol);
        }
    }

    /// <summary>
    /// Draws a compact hair silhouette icon (crown and side locks), crossed out with a diagonal slash when hair is hidden.
    /// </summary>
    static void DrawHairToggleIcon(KitCanvas canvas, UiRect r, bool hidden, bool hovered, float s)
    {
        var ink = hidden
            ? (hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main with { W = 0.72f })
            : (hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main with { W = 0.88f });
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        float crownW = MathF.Round(r.Width * 0.56f);
        float crownH = MathF.Round(r.Height * 0.36f);
        float crownX = MathF.Round(cx - crownW * 0.5f);
        float crownY = MathF.Round(cy - r.Height * 0.28f);

        // Crown cap with side locks framing an open face area.
        canvas.Renderer.Rect(new UiRect(crownX, crownY, crownW, crownH), ink, crownH * 0.45f);
        float lockW = MathF.Max(2f, MathF.Round(r.Width * 0.14f));
        float lockH = MathF.Round(r.Height * 0.34f);
        float lockY = MathF.Round(crownY + crownH * 0.52f);
        canvas.Renderer.Rect(new UiRect(crownX, lockY, lockW, lockH), ink, lockW * 0.35f);
        canvas.Renderer.Rect(new UiRect(crownX + crownW - lockW, lockY, lockW, lockH), ink, lockW * 0.35f);

        if (hidden)
        {
            float dx = MathF.Round(r.Width * 0.34f);
            float dy = MathF.Round(r.Height * 0.34f);
            var slashCol = hovered ? canvas.Tokens.PaperLight : UiTokens.Hex(0xe07050);
            canvas.Renderer.Line(new Vector2(cx - dx, cy + dy), new Vector2(cx + dx, cy - dy), MathF.Max(1.4f, MathF.Round(1.5f * s)), slashCol);
        }
    }

    /// <summary>
    /// A pointed drop of dye, crossed out when the item is undyed.
    /// </summary>
    static void DrawDyeDrop(KitCanvas canvas, UiRect r, bool disabled)
    {
        var ink = disabled ? canvas.Tokens.Main : UiTokens.Hex(0xe5ae61);
        float x = r.X + r.Width * 0.5f;
        float y = r.Y + r.Height * 0.57f;
        float radius = r.Width * 0.23f;
        canvas.Renderer.Rect(new UiRect(x - radius, y - radius, 2 * radius, 2 * radius), ink, radius);
        for (int i = 0; i < radius * 1.6f; i++)
        {
            float half = 0.5f + i * 0.5f;
            canvas.Renderer.Rect(new UiRect(x - half, y - radius * 1.8f + i, 2 * half, 1), ink);
        }

        if (disabled)
            canvas.Renderer.Line(new(x - radius, y + radius), new(x + radius, y - 1.5f * radius), 2f, UiTokens.Hex(0xe07050));
    }

    /// <summary>
    /// Rounds <paramref name="value"/> to an integer of at least <paramref name="min"/> that matches the even/odd parity of <paramref name="target"/>
    /// so <c>(target - result) / 2</c> is an exact pixel offset.
    /// </summary>
    static int SnapParity(float value, int target, int min)
    {
        int v = Math.Max(min, (int)MathF.Round(value));
        if ((v & 1) != (target & 1))
            v += value >= v || v - 1 < min ? 1 : -1;

        return v;
    }

    /// <summary>
    /// Draws a small forged caption button (Close <c>x</c> or a geometric push-pin tack icon).
    /// </summary>
    static void DrawMiniForgedButton(KitCanvas canvas, UiRect r, string glyph, bool isPin, bool selected, bool hovered, bool danger, float s)
    {
        float rad = 3f * s;
        var rim = selected ? canvas.Tokens.PaperLight with { W = 0.34f }
            : hovered ? canvas.Tokens.PaperLight with { W = 0.36f }
            : canvas.Tokens.Main with { W = 0.20f };

        var atlas = canvas.Renderer.Atlas;
        if (!isPin && glyph == "x" && atlas.HasAtlas && atlas.CloseNormal.Valid)
        {
            var closeSprite = hovered && atlas.CloseHover.Valid ? atlas.CloseHover : atlas.CloseNormal;
            canvas.Renderer.Sprite(closeSprite, r, Vector4.One, rad, rim, 1f);
            return;
        }

        // A pinned pin is sunk like a pressed button; otherwise the raised skin, brighter under the pointer.
        float bright = selected || hovered ? 0.94f : 0.78f;
        var tint = danger ? new Vector4(bright * 1.05f, bright * 0.82f, bright * 0.80f, 1f) : new Vector4(bright, bright, bright, 1f);
        var skin = selected ? atlas.ButtonPressed : atlas.ButtonRaised;
        if (atlas.HasAtlas && skin.Valid)
            canvas.Renderer.NineSlice(skin, r, 5f * s, 5f * s, rad, tint, rim, 1f, selected ? 0f : 0.08f);
        else
            canvas.Renderer.Rect(r, canvas.Tokens.Plate, rad, rim, 1f);

        var ink = selected || hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        if (isPin)
        {
            float cx = r.X + r.Width * 0.5f;
            float cy = r.Y + r.Height * 0.5f;
            float headW = MathF.Round(7f * s), headH = MathF.Round(3.5f * s);
            float barW = MathF.Round(9f * s), barH = MathF.Round(2f * s);
            float stemW = MathF.Max(1.5f, MathF.Round(2f * s)), stemH = MathF.Round(5f * s);
            canvas.Renderer.Rect(new UiRect(cx - headW * 0.5f, cy - 5.5f * s, headW, headH), ink, 1f * s);
            canvas.Renderer.Rect(new UiRect(cx - barW * 0.5f, cy - 1.5f * s, barW, barH), ink, 0.5f * s);
            canvas.Renderer.Rect(new UiRect(cx - stemW * 0.5f, cy + 0.5f * s, stemW, stemH), ink);
            return;
        }

        float px = Math.Clamp(r.Height * 0.52f, 10f * s, 12.5f * s);
        canvas.DrawCenteredText(glyph, r, px, ink);
    }

    /// <summary>
    /// Draws a standalone progress or life bar widget (used on crafting/production building windows).
    /// </summary>
    static void DrawProgressBarControl(KitCanvas canvas, UiControl c, float s)
    {
        var atlas = canvas.Renderer.Atlas;
        float rad = canvas.Tokens.RadiusBar * s;

        if (c.Skin.Contains("Empty", StringComparison.OrdinalIgnoreCase))
        {
            if (atlas.HasAtlas && atlas.ProgressEmpty.Valid)
                canvas.Renderer.Sprite(atlas.ProgressEmpty, c.Bounds, Vector4.One, rad, canvas.Tokens.Main with { W = 0.16f }, 1f);
            else
                canvas.Well(c.Bounds, 2f);
        }
        else if (c.Skin.Equals("Kenshi_ProgressBarSkin", StringComparison.OrdinalIgnoreCase)
            || c.Skin.Contains("Frame", StringComparison.OrdinalIgnoreCase))
        {
            canvas.Renderer.Rect(c.Bounds, Vector4.Zero, rad, canvas.Tokens.Main with { W = 0.20f }, 1f);
        }
        else if (c.Skin.Contains("ProgressBar", StringComparison.Ordinal) && atlas.HasAtlas && atlas.ProgressFilled.Valid)
        {
            canvas.Renderer.Sprite(atlas.ProgressFilled, c.Bounds, Vector4.One, rad);
        }
        else if (atlas.HasAtlas && atlas.BarLife.Valid)
        {
            canvas.Renderer.Sprite(atlas.BarLife, c.Bounds, Vector4.One, rad);
        }
        else
        {
            canvas.Renderer.Rect(c.Bounds, canvas.Tokens.Good, rad);
        }
    }

    /// <summary>
    /// Collects the fill fraction (<c>0..1</c>) of every template-backed MyGUI <c>ProgressBar</c> in <paramref name="controls"/> from its
    /// <c>TrackPlace</c> and <c>@track</c> controls; returns <see langword="null"/> when none are present.
    /// </summary>
    static Dictionary<string, float>? CollectProgressBars(IReadOnlyList<UiControl> controls)
    {
        Dictionary<string, float>? bars = null;

        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (c.Type != "ProgressBar" || string.IsNullOrEmpty(c.Name)) continue;

            UiControl? place = null;
            UiControl? fill = null;
            string trackName = c.Name + "@track";

            for (int j = i + 1; j < controls.Count; j++)
            {
                var child = controls[j];
                if (child.Properties.GetValueOrDefault("TemplateOwner") == c.Name
                    && child.Properties.GetValueOrDefault("TemplatePart") == "TrackPlace")
                {
                    place = child;
                }
                else if (child.Name == trackName)
                {
                    fill = child;
                }
            }

            if (place is null) continue;

            float fraction = place.Bounds.Width > 0.5f && fill is not null
                ? Math.Clamp(fill.Bounds.Width / place.Bounds.Width, 0f, 1f)
                : 0f;
            bars ??= new Dictionary<string, float>(StringComparer.Ordinal);
            bars[c.Name] = fraction;
        }

        return bars;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is a template child (<c>TrackPlace</c>, frame overlay) or <c>@track</c> fill of a <c>ProgressBar</c>
    /// already rendered by <see cref="KitCanvas.ProgressBar"/>.
    /// </summary>
    static bool IsProgressBarPart(UiControl c, Dictionary<string, float> progressBars)
    {
        if (c.Name.EndsWith("@track", StringComparison.Ordinal) && progressBars.ContainsKey(c.Name[..^6]))
            return true;

        if (c.Type != "TextBox" && c.Properties.TryGetValue("TemplateOwner", out string? owner) && progressBars.ContainsKey(owner))
            return true;

        return false;
    }

    /// <summary>
    /// Draws a scrollbar (such as the Trader stock or bag scroll view) using the unified slim <see cref="KitCanvas.DrawSlimScrollbar"/> style.
    /// Drawn once per bar when visiting the thumb so track and thumb share one hover/drag expansion animation.
    /// </summary>
    static void DrawScrollPart(KitCanvas canvas, PlayerInterface player, string screenId, IReadOnlyList<UiControl> controls,
        List<UiRect> paperRects, UiControl c, Vector2 ptr, float s)
    {
        string part = c.Properties.GetValueOrDefault("TemplatePart") ?? "";
        bool isThumb = part == "Track" || c.Name.EndsWith("-thumb", StringComparison.Ordinal);
        if (!isThumb) return;

        string? owner = c.Properties.GetValueOrDefault("TemplateOwner");
        var trackR = FindScrollTrackBounds(player, screenId, controls, owner, c);
        bool hov = trackR.Contains(ptr.X, ptr.Y) || c.Bounds.Contains(ptr.X, ptr.Y);
        bool dragging = owner is not null
            ? player.FaithfulScreens.IsDraggingScrollBar(screenId, owner)
            : player.ScrollBars.ScrollDrag is { Screen: var dragScreen } && dragScreen == screenId;

        bool onLightPaper = !canvas.Tokens.DarkPaper && InsideAny(paperRects, trackR);
        float anchorX = trackR.X + trackR.Width * 0.5f;
        float thumbH = MathF.Min(trackR.Height, MathF.Max(12f * s, c.Bounds.Height));
        float thumbY = Math.Clamp(c.Bounds.Y, trackR.Y, trackR.Y + MathF.Max(0f, trackR.Height - thumbH));
        ulong id = KitMotion.Id(0x4200u, StringComparer.Ordinal.GetHashCode(owner ?? screenId));

        canvas.DrawSlimScrollbar(id, anchorX, trackR.Y, trackR.Height, thumbY, thumbH, hov, dragging, alignRight: false,
            onLightPaper: onLightPaper);
    }

    /// <summary>
    /// Finds the vertical track bounds for a scrollbar thumb: its sibling <c>TrackPlace</c> for a MyGUI <c>ScrollBar</c>, else its entry in
    /// <see cref="ScrollBars.InventoryTracks"/>.
    /// </summary>
    static UiRect FindScrollTrackBounds(PlayerInterface player, string screenId, IReadOnlyList<UiControl> controls, string? owner, UiControl thumb)
    {
        if (owner is not null)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                var sibling = controls[i];
                if (sibling.Properties.GetValueOrDefault("TemplateOwner") == owner
                    && sibling.Properties.GetValueOrDefault("TemplatePart") == "TrackPlace")
                    return sibling.Bounds;
            }
        }
        else if (player.ScrollBars.InventoryTracks.TryGetValue(screenId, out var track))
        {
            return track.Track;
        }

        return thumb.Bounds;
    }

    /// <summary>
    /// The most lines a layout's <c>WordWrap</c> text takes: its box is one line high, and a third would run over the items below it.
    /// </summary>
    const int MaxWrappedLines = 2;

    /// <summary>
    /// Draws aligned text from a <see cref="UiControl"/>, choosing crisp dark parchment ink inside parchment cards, bright bone/brass ink for
    /// section captions on rust plates, and shadowed white ink for item stack quantities. A layout's <c>WordWrap</c> text wider than its box takes
    /// up to <see cref="MaxWrappedLines"/> lines, so a longer translation keeps its end; any other text is cut to one line.
    /// </summary>
    static void DrawAlignedText(KitCanvas canvas, UiControl c, bool paperInk, float s)
    {
        var (plain, inlineHex) = MeitouPanelHelpers.StripMyGuiTags(c.Caption);
        if (string.IsNullOrWhiteSpace(plain)) return;

        bool isItemOverlay = c.Properties.ContainsKey(TooltipRuntime.ItemTipKey);
        string align = c.Properties.GetValueOrDefault("TextAlign") ?? "Left Top";

        Vector4 col;
        if (isItemOverlay)
        {
            col = Vector4.One;
        }
        else if (paperInk)
        {
            string? propCol = inlineHex ?? c.Properties.GetValueOrDefault("TextColour");
            col = propCol is not null ? MeitouPanelHelpers.PaperInkFor(canvas.Tokens, propCol)
                : c.TextColour is { W: > 0.01f } tc ? ResolveDarkerPaperInk(canvas.Tokens, tc)
                : canvas.Tokens.Secondary;
        }
        else
        {
            string? propCol = inlineHex ?? c.Properties.GetValueOrDefault("TextColour");
            bool isSlotLabel = c.Name.StartsWith("lb", StringComparison.Ordinal) || c.Name.EndsWith("Title", StringComparison.Ordinal)
                || c.Name.EndsWith("Label", StringComparison.Ordinal) || c.Name == "MainSectionName";
            col = isSlotLabel ? canvas.Tokens.BrassLight
                : propCol is not null ? MeitouPanelHelpers.DarkInkFor(canvas.Tokens, propCol)
                : canvas.Tokens.Main;
        }

        float basePx = isItemOverlay ? 11.5f * s : paperInk ? 12f * s : 11.5f * s;
        if (c.Bounds.Height > 0f && !isItemOverlay)
            basePx = MathF.Min(basePx, MathF.Max(9.5f * s, c.Bounds.Height * 0.72f));

        float pad = isItemOverlay ? 3f * s : 2f * s;
        float maxW = MathF.Max(8f, c.Bounds.Width - pad * 2f);
        bool wraps = !isItemOverlay && c.Properties.GetValueOrDefault("WordWrap") == "true" && canvas.Renderer.MeasureText(plain, basePx) > maxW;
        var lines = wraps ? canvas.Renderer.WrapText(plain, maxW, basePx) : null;
        if (lines is { Count: > MaxWrappedLines })
        {
            string rest = string.Join(' ', lines.Skip(MaxWrappedLines - 1));
            lines = [.. lines.Take(MaxWrappedLines - 1), canvas.Renderer.FitText(rest, maxW, basePx)];
        }

        string fitted = lines is null ? canvas.Renderer.FitText(plain, maxW, basePx) : "";
        float lineH = canvas.Renderer.LineHeight(basePx);
        float textH = lineH * (lines?.Count ?? 1);

        var padded = new UiRect(c.Bounds.X + pad, c.Bounds.Y, c.Bounds.Width - pad * 2f, c.Bounds.Height);

        float y = align.Contains("Bottom", StringComparison.OrdinalIgnoreCase)
            ? c.Bounds.Y + c.Bounds.Height - pad - textH
            : align.Contains("Top", StringComparison.OrdinalIgnoreCase) && !align.Contains("VCenter", StringComparison.OrdinalIgnoreCase)
                ? c.Bounds.Y + pad
                : c.Bounds.Y + (c.Bounds.Height - textH) * 0.5f;

        for (int i = 0; i < (lines?.Count ?? 1); i++, y += lineH)
        {
            string line = lines?[i] ?? fitted;
            float x = UiTextLayout.LineLeft(padded, canvas.Renderer.MeasureText(line, basePx), align);
            if (isItemOverlay)
                canvas.Renderer.DrawText(line, x + 1f, y + 1f, basePx, new Vector4(0f, 0f, 0f, 0.90f), shadow: true);

            canvas.Renderer.DrawText(line, x, y, basePx, col);
        }
    }

    #endregion

    #region Predicates & Helpers

    /// <summary>
    /// Whether <paramref name="c"/> is part of the MyGUI window frame/caption chrome replaced by our native plate &amp; parchment header.
    /// </summary>
    static bool IsWindowChrome(UiControl c)
    {
        if (c.Action.StartsWith("mygui:close", StringComparison.Ordinal) || c.Action.StartsWith("mygui:pin", StringComparison.Ordinal))
            return true;

        string owner = c.Properties.GetValueOrDefault("TemplateOwner") ?? "";
        string part = c.Properties.GetValueOrDefault("TemplatePart") ?? "";
        if (string.Equals(owner, "root", StringComparison.OrdinalIgnoreCase) && part is not ("Track" or "TrackPlace")) return true;
        if (c.Skin.Contains("Window", StringComparison.Ordinal) && c.Type == "Widget") return true;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is a Kenshi parchment panel/text-box skin that should render as a worn <see cref="KitCanvas.PaperCard"/>.
    /// </summary>
    static bool IsParchmentSurface(UiControl c) =>
        c.Skin is "Kenshi_GenericTextBoxSkin" or "Kenshi_GenericTextBoxFlatSkin" or "Kenshi_GenericTextBoxFlat"
            or "Kenshi_GenericTextBoxFlatSmall";

    /// <summary>
    /// Whether <paramref name="c"/> is an equipment slot or item grid widget.
    /// </summary>
    static bool IsInventorySlot(UiControl c) =>
        c.Skin.Contains("InventorySlot", StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="c"/> is an item cell background quad.
    /// </summary>
    static bool IsItemBackground(UiControl c) =>
        c.Name.EndsWith("-background", StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="c"/> is an item cell icon quad.
    /// </summary>
    static bool IsItemIcon(UiControl c) =>
        c.Type == "ImageBox" && c.Name.EndsWith("-icon", StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="c"/> is a progress or life bar widget.
    /// </summary>
    static bool IsProgressBar(UiControl c) =>
        c.Skin.Contains("LifeBar", StringComparison.Ordinal) || c.Skin.Contains("ProgressBar", StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="c"/> is part of a scroll view or scroll bar.
    /// </summary>
    static bool IsScrollPart(UiControl c)
    {
        string part = c.Properties.GetValueOrDefault("TemplatePart") ?? "";
        return part is "Track" or "TrackPlace" or "FirstPart" or "SecondPart" or "Start"
            || string.Equals(part, "end", StringComparison.OrdinalIgnoreCase)
            || c.Name.EndsWith("-thumb", StringComparison.Ordinal)
            || c.Name.EndsWith("-track", StringComparison.Ordinal)
            || c.Skin.Contains("scroll", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the center of <paramref name="bounds"/> lies inside any rectangle in <paramref name="rects"/>.
    /// </summary>
    static bool InsideAny(List<UiRect> rects, UiRect bounds)
    {
        float cx = bounds.X + bounds.Width * 0.5f;
        float cy = bounds.Y + bounds.Height * 0.5f;
        for (int i = 0; i < rects.Count; i++)
            if (rects[i].Contains(cx, cy)) return true;

        return false;
    }

    /// <summary>
    /// Parses a space-separated <c>TileSize</c> property (<c>cellW cellH</c>).
    /// </summary>
    static bool TryParseTileSize(IReadOnlyDictionary<string, string> props, out float w, out float h)
    {
        w = 0f;
        h = 0f;
        if (!props.TryGetValue("TileSize", out string? raw)) return false;
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2
            && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out w)
            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out h);
    }

    /// <summary>
    /// Ensures a parsed RGBA vector remains legible as ink on worn parchment: dark on the game's, light on a UI mod's dark one.
    /// </summary>
    static Vector4 ResolveDarkerPaperInk(UiTokens tokens, Vector4 c)
    {
        if (tokens.DarkPaper) return MeitouPanelHelpers.LiftDarkInk(tokens, c);

        float luma = c.X * 0.299f + c.Y * 0.587f + c.Z * 0.114f;
        if (luma > 0.55f) return tokens.Secondary;
        return c;
    }

    #endregion
}
