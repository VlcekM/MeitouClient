using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 1 (FACTION): two-column Faction view with scrollable diverging relation bars on the left, and the editable Faction Nameplate,
/// Meitou-only Faction Colour picker with live 3D NPC and inventory item previews, and Information ledger on the right.
/// </summary>
internal sealed class OverviewFactionTab
{
    #region Faction Colour State

    /// <summary>
    /// Default primary dye colour shown before the player picks one (burnt crimson).
    /// </summary>
    const int DefaultPrimary = 0x9E2B25;

    /// <summary>
    /// Default secondary dye colour shown before the player picks one (dark warm leather).
    /// </summary>
    const int DefaultSecondary = 0x3B3028;

    /// <summary>
    /// Working primary dye RGB (<c>0xRRGGBB</c>) currently previewed in the colour picker.
    /// </summary>
    int _color1 = DefaultPrimary;

    /// <summary>
    /// Working secondary dye RGB (<c>0xRRGGBB</c>) currently previewed in the colour picker.
    /// </summary>
    int _color2 = DefaultSecondary;

    /// <summary>
    /// Which dye channel the colour picker is currently editing (false: primary, true: secondary).
    /// </summary>
    bool _editingSecondary;

    /// <summary>
    /// Last synced faction colour id from the simulation snapshot (detects save loads or external changes).
    /// </summary>
    string? _syncedFactionColour;

    /// <summary>
    /// Whether the picker has been initialized from the simulation's current faction colour.
    /// </summary>
    bool _colourInitialized;

    /// <summary>
    /// Current camera orbit yaw (radians) for the live 3D NPC preview.
    /// </summary>
    float _npcYaw = 0.28f;

    /// <summary>
    /// Pointer X recorded on the previous frame while dragging the 3D NPC preview to orbit.
    /// </summary>
    float _npcDragLastX;

    /// <summary>
    /// Whether the user was dragging the 3D NPC preview on the previous frame.
    /// </summary>
    bool _npcDragging;

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the Faction tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 14f * s;
        float leftW = MathF.Round((r.Width - gap) * 0.44f);
        var leftR = new UiRect(r.X, r.Y, leftW, r.Height);
        var rightR = new UiRect(r.X + leftW + gap, r.Y, r.Width - leftW - gap, r.Height);

        DrawRelationsPane(canvas, player, leftR, s);
        DrawInfoPane(canvas, player, rightR, s);
    }

    /// <summary>
    /// Draws the left scrollable Relations well with Kenshi's diverging red/green relation bars and numeric standings.
    /// </summary>
    static void DrawRelationsPane(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Relations"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        IReadOnlyList<FactionListRow> sorted = [.. (player.FactionWindow.FactionRelations?.Invoke() ?? [])
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
        var factions = player.FactionWindow.ArrangeList?.Invoke(sorted) ?? sorted;

        float pad = 8f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, wellR.Height - pad * 2f);
        float rowH = 28f * s, rowGap = 4f * s;
        float contentH = factions.Count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x7300u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        if (factions.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No factions met yet"), innerR, 12.5f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float y = innerR.Y - scroll;
            for (int i = 0; i < factions.Count; i++)
            {
                var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
                if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                    DrawRelationRow(canvas, factions[i], rowR, (i & 1) == 1, s);
                y += rowH + rowGap;
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a single faction relation row (or a mod heading row when <see cref="FactionListRow.Faction"/> &lt; 0).
    /// </summary>
    static void DrawRelationRow(KitCanvas canvas, FactionListRow row, UiRect r, bool alt, float s)
    {
        if (row.Faction < 0)
        {
            MeitouPanelHelpers.DrawSectionHeader(canvas, row.Name ?? "", r, s);
            return;
        }

        float rel = float.IsFinite(row.Relation) ? Math.Clamp(row.Relation, -100f, 100f) : 0f;
        var rowFill = alt ? UiTokens.Rgba(34, 29, 24, 0.80f) : UiTokens.Rgba(26, 22, 19, 0.78f);
        canvas.Renderer.Rect(r, rowFill, 3f * s, canvas.Tokens.PlateRimSoft, 1f);

        float padX = 9f * s;
        float numW = 36f * s;
        float barW = Math.Clamp(r.Width * 0.36f, 96f * s, 185f * s);
        float barH = 11f * s;
        float numX = r.X + r.Width - padX - numW;
        float barX = numX - 10f * s - barW;
        float nameMaxW = MathF.Max(20f, barX - (r.X + padX) - 8f * s);

        float px = 12.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        string name = canvas.Renderer.FitText(row.Name ?? "", nameMaxW, px);
        canvas.Renderer.DrawText(name, r.X + padX, ty, px, canvas.Tokens.Main);

        // Diverging relation bar: negative grows left from center in red, positive grows right in olive-green.
        var barR = new UiRect(barX, r.Y + (r.Height - barH) * 0.5f, barW, barH);
        canvas.Renderer.Rect(barR, UiTokens.Rgba(12, 10, 9, 0.92f), 2f * s, canvas.Tokens.MetalEdge, 1f);
        float midX = barR.X + barR.Width * 0.5f;
        float halfW = (barR.Width - 2f) * 0.5f;
        var atlas = canvas.Renderer.Atlas;

        if (rel < -0.5f)
        {
            float w = halfW * (-rel / 100f);
            var fillR = new UiRect(midX - w, barR.Y + 1f, w, barR.Height - 2f);
            if (atlas.HasAtlas && atlas.BarHurt.Valid) canvas.Renderer.Sprite(atlas.BarHurt, fillR, Vector4.One);
            else canvas.Renderer.Rect(fillR, canvas.Tokens.BadBright);
        }
        else if (rel > 0.5f)
        {
            float w = halfW * (rel / 100f);
            var fillR = new UiRect(midX, barR.Y + 1f, w, barR.Height - 2f);
            if (atlas.HasAtlas && atlas.BarLife.Valid) canvas.Renderer.Sprite(atlas.BarLife, fillR, Vector4.One);
            else canvas.Renderer.Rect(fillR, canvas.Tokens.Good);
        }

        // Center zero tick mark.
        canvas.Renderer.Rect(new UiRect(midX - 0.5f, barR.Y, 1f, barR.Height), canvas.Tokens.PaperLight with { W = 0.40f });

        var valCol = rel < -30f ? canvas.Tokens.BadBright : rel > 60f ? canvas.Tokens.Good : canvas.Tokens.Main;
        string valText = ((int)rel).ToString(CultureInfo.InvariantCulture);
        canvas.DrawRightText(valText, new UiRect(numX, r.Y, numW, r.Height), px, valCol);
    }

    /// <summary>
    /// Draws the right pane: editable Faction Name card, Faction Colour picker with live previews, and the Information ledger.
    /// </summary>
    void DrawInfoPane(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float nameBottom = DrawNameCard(canvas, player, r, s);
        float dyeBottom = DrawFactionColourCard(canvas, player, r, nameBottom, s);
        DrawInformation(canvas, player, r, dyeBottom, s);
    }

    /// <summary>
    /// Draws the Faction Name header and its editable card at the top of <paramref name="r"/>; returns the card's bottom.
    /// </summary>
    static float DrawNameCard(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Faction name"), new UiRect(r.X, r.Y, r.Width, headH), s);

        float nameH = 34f * s;
        var nameCardR = new UiRect(r.X, r.Y + headH + 4f * s, r.Width, nameH);
        canvas.PaperCard(nameCardR, 4f, dropShadow: false);

        string factionName = player.FactionName?.Invoke(player.Viewer.Faction) ?? "Nameless";
        var editR = new UiRect(nameCardR.X + 8f * s, nameCardR.Y + 4f * s, nameCardR.Width - 16f * s, nameCardR.Height - 8f * s);
        ulong nameId = KitMotion.Id(0x7310u);
        if (canvas.EditableLabel(nameId, editR, factionName, canEdit: true, fontSize: 15f, colour: canvas.Tokens.Secondary) is { } renamed)
            player.FactionWindow.SubmitFactionName(renamed);

        return nameCardR.Y + nameCardR.Height;
    }

    /// <summary>
    /// Draws the Meitou-only Faction Colour section: primary/secondary colour picker on the left, live 3D NPC and inventory item previews on the
    /// right. Returns the card's bottom edge.
    /// </summary>
    float DrawFactionColourCard(KitCanvas canvas, PlayerInterface player, UiRect r, float top, float s)
    {
        SyncFactionColour(player);

        float headH = 18f * s;
        float headY = top + 10f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Faction colour"), new UiRect(r.X, headY, r.Width, headH), s);

        float cardY = headY + headH + 4f * s;
        float maxCardH = MathF.Max(220f * s, r.Y + r.Height - cardY - 125f * s);
        float cardH = MathF.Min(308f * s, maxCardH);
        var cardR = new UiRect(r.X, cardY, r.Width, cardH);
        MeitouPanelHelpers.DrawWarmWell(canvas, cardR, 4f);

        float pad = 8f * s;
        float colGap = 10f * s;
        var innerR = new UiRect(cardR.X + pad, cardR.Y + pad, cardR.Width - pad * 2f, cardR.Height - pad * 2f);
        float pickerW = MathF.Round((innerR.Width - colGap) * 0.48f);
        var pickerAreaR = new UiRect(innerR.X, innerR.Y, pickerW, innerR.Height);
        var previewAreaR = new UiRect(innerR.X + pickerW + colGap, innerR.Y, innerR.Width - pickerW - colGap, innerR.Height);

        DrawColourPickerColumn(canvas, player, pickerAreaR, s);
        DrawPreviewsColumn(canvas, player, previewAreaR, s);
        return cardR.Y + cardR.Height;
    }

    /// <summary>
    /// Draws the colour channel selector (Primary / Secondary), the <see cref="KitColorPicker"/>, and Apply / Reset actions.
    /// </summary>
    void DrawColourPickerColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 6f * s;
        float topH = 24f * s;
        float bottomH = 24f * s;
        float btnGap = 5f * s;
        float halfW = (r.Width - btnGap) * 0.5f;

        // Primary / Secondary channel toggle buttons with live colour pips.
        var priR = new UiRect(r.X, r.Y, halfW, topH);
        var secR = new UiRect(r.X + halfW + btnGap, r.Y, halfW, topH);
        if (DrawChannelButton(canvas, KitMotion.Id(0x7330u), priR, Loc.Tr("Primary"), _color1, !_editingSecondary, s))
            _editingSecondary = false;
        if (DrawChannelButton(canvas, KitMotion.Id(0x7331u), secR, Loc.Tr("Secondary"), _color2, _editingSecondary, s))
            _editingSecondary = true;

        var pickerR = new UiRect(r.X, r.Y + topH + gap, r.Width, MathF.Max(100f * s, r.Height - topH - bottomH - gap * 2f));
        int activeRgb = _editingSecondary ? _color2 : _color1;
        var pick = canvas.ColorPicker(KitMotion.Id(0x7332u), pickerR, activeRgb, showPresets: true);
        if (pick.Changed)
        {
            if (_editingSecondary) _color2 = pick.Rgb;
            else _color1 = pick.Rgb;
        }

        // Bottom action row: Reset & Apply.
        float actionY = r.Y + r.Height - bottomH;
        string? saved = player.FactionWindow.FactionColour?.Invoke();
        string pendingId = ItemColours.CustomId(_color1, _color2);
        bool hasCustom = !string.IsNullOrEmpty(saved);
        bool dirty = !string.Equals(saved, pendingId, StringComparison.Ordinal);

        var resetR = new UiRect(r.X, actionY, halfW, bottomH);
        var applyR = new UiRect(r.X + halfW + btnGap, actionY, halfW, bottomH);

        if (canvas.ForgedButton(KitMotion.Id(0x7333u), resetR, Loc.Tr("Reset"), disabled: !hasCustom, fontSize: 11f,
            tooltip: Loc.Tr("Clear custom faction dye")))
        {
            player.FactionWindow.SubmitFactionColour(null);
        }

        if (canvas.PaperButton(KitMotion.Id(0x7334u), applyR, Loc.Tr("Apply"), disabled: !dirty, fontSize: 11f,
            tooltip: Loc.Tr("Apply colour to faction uniforms")))
        {
            player.FactionWindow.SubmitFactionColour(pendingId);
        }
    }

    /// <summary>
    /// Draws a Primary / Secondary dye channel button with its live colour swatch chip.
    /// </summary>
    static bool DrawChannelButton(KitCanvas canvas, ulong id, UiRect r, string label, int rgb, bool selected, float s)
    {
        var (clicked, _, _, drawR, textCol) = canvas.ForgedButtonFrame(id, r, selected: selected);
        float chip = MathF.Min(12f * s, drawR.Height - 8f * s);
        var chipR = new UiRect(drawR.X + 7f * s, drawR.Y + (drawR.Height - chip) * 0.5f, chip, chip);
        canvas.Renderer.Rect(chipR, KitColorPicker.RgbToVector4(rgb), 2f * s, canvas.Tokens.PaperLight with { W = 0.55f }, 1f);

        var textR = new UiRect(chipR.X + chip + 5f * s, drawR.Y, MathF.Max(10f, drawR.Width - (chip + 16f * s)), drawR.Height);
        canvas.DrawCenteredText(label, textR, 11f * s, textCol, 0.4f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Draws the right preview column: live 3D random NPC wearing dyed gear on the left and live dyed inventory item slot on the right.
    /// </summary>
    void DrawPreviewsColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 8f * s;
        float itemColW = MathF.Round(Math.Clamp(r.Width * 0.36f, 82f * s, 118f * s));
        float npcW = MathF.Max(80f * s, r.Width - itemColW - gap);
        var npcColR = new UiRect(r.X, r.Y, npcW, r.Height);
        var itemColR = new UiRect(r.X + npcW + gap, r.Y, itemColW, r.Height);

        DrawNpcPreview(canvas, player, npcColR, s);
        DrawItemPreview(canvas, player, itemColR, s);
    }

    /// <summary>
    /// Draws the live 3D random NPC preview with click-drag rotation and a randomize button.
    /// </summary>
    void DrawNpcPreview(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float btnH = 24f * s;
        float gap = 6f * s;
        var viewR = new UiRect(r.X, r.Y, r.Width, MathF.Max(64f * s, r.Height - btnH - gap));

        // Recessed studio backdrop with subtle radial spotlight.
        canvas.Renderer.Rect(viewR, UiTokens.Rgba(13, 11, 10, 0.94f), 3f * s, canvas.Tokens.MetalEdge, 1f);
        canvas.Renderer.RadialGradient(viewR, UiTokens.Rgba(58, 49, 41, 0.42f), UiTokens.Rgba(10, 8, 7, 0f), 3f * s,
            new Vector2(0f, -viewR.Height * 0.08f));

        // Drag horizontally to orbit the preview NPC.
        var (_, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x7340u), viewR, Loc.Tr("Drag to rotate preview"),
            focusable: false, silent: true);
        if (pressed)
        {
            if (_npcDragging) _npcYaw -= (canvas.Input.Pointer.X - _npcDragLastX) * 0.012f;
            _npcDragLastX = canvas.Input.Pointer.X;
            _npcDragging = true;
        }
        else
        {
            _npcDragging = false;
        }

        int reqW = Math.Clamp((int)MathF.Round(viewR.Width), 64, 1024);
        int reqH = Math.Clamp((int)MathF.Round(viewR.Height), 64, 1024);
        player.FactionWindow.RequestDyePreview?.Invoke(_color1, _color2, _npcYaw, reqW, reqH);

        if (player.UiTextures?.TryGetTextureSampled(FactionDyePreviewHost.NpcTextureName) is { } tex)
        {
            canvas.Renderer.Texture(tex.Sampled, viewR, new Vector4(0f, 0f, 1f, 1f), Vector4.One, 3f * s, flipV: true);
        }
        else
        {
            canvas.DrawCenteredText(Loc.Tr("Loading..."), viewR, 11.5f * s, canvas.Tokens.GreyedBright);
        }

        var rollR = new UiRect(r.X, viewR.Y + viewR.Height + gap, r.Width, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x7341u), rollR, Loc.Tr("Random NPC"), fontSize: 10.5f,
            tooltip: Loc.Tr("Roll a random NPC and outfit")))
        {
            player.FactionWindow.RandomizeDyePreviewNpc?.Invoke();
        }
    }

    /// <summary>
    /// Draws the live inventory item preview inside a Meitou inventory-style slot well with item name and cycle button.
    /// </summary>
    static void DrawItemPreview(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float labelH = 16f * s;
        float btnH = 24f * s;
        float nameH = 28f * s;
        float gap = 5f * s;

        canvas.DrawCenteredText(Loc.Tr("Inventory"), new UiRect(r.X, r.Y, r.Width, labelH), 10.5f * s, canvas.Tokens.GreyedBright,
            0.5f * s, uppercase: true);

        float slotTop = r.Y + labelH + 3f * s;
        float availH = MathF.Max(48f * s, r.Height - labelH - 3f * s - nameH - btnH - gap * 2f);
        var (itemName, cellsW, cellsH) = player.FactionWindow.DyePreviewItem?.Invoke() ?? ("", 2, 3);

        // Fit an inventory-proportioned slot frame inside the available area.
        float aspect = (float)Math.Max(1, cellsW) / Math.Max(1, cellsH);
        float boxW = r.Width;
        float boxH = boxW / aspect;
        if (boxH > availH)
        {
            boxH = availH;
            boxW = MathF.Min(r.Width, boxH * aspect);
        }

        var slotR = new UiRect(r.X + (r.Width - boxW) * 0.5f, slotTop + (availH - boxH) * 0.5f, boxW, boxH);
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x7342u), slotR, Loc.Tr("Click to cycle preview item"));
        if (clicked) player.FactionWindow.NextDyePreviewItem?.Invoke();

        // Inventory slot backing and subtle cell grid lines.
        var slotFill = hovered ? UiTokens.Rgba(26, 22, 19, 0.92f) : UiTokens.Rgba(14, 12, 11, 0.90f);
        var slotRim = hovered ? canvas.Tokens.PaperLight with { W = 0.45f } : canvas.Tokens.MetalEdge;
        canvas.Renderer.Rect(slotR, slotFill, 3f * s, slotRim, 1f);
        DrawSlotGrid(canvas, slotR, cellsW, cellsH);

        if (player.UiTextures?.TryGetTextureSampled(FactionDyePreviewHost.ItemTextureName) is { } tex)
        {
            float pad = 4f * s;
            var iconR = new UiRect(slotR.X + pad, slotR.Y + pad, MathF.Max(8f, slotR.Width - pad * 2f), MathF.Max(8f, slotR.Height - pad * 2f));
            canvas.Renderer.Texture(tex.Sampled, iconR, new Vector4(0f, 0f, 1f, 1f), Vector4.One, 0f, flipV: true);
        }
        else
        {
            canvas.DrawCenteredText("...", slotR, 12f * s, canvas.Tokens.GreyedBright);
        }

        float nameY = r.Y + r.Height - btnH - gap - nameH;
        string fitted = canvas.Renderer.FitText(itemName, r.Width, 10.5f * s);
        canvas.DrawCenteredText(fitted, new UiRect(r.X, nameY, r.Width, nameH), 10.5f * s, canvas.Tokens.Main);

        var nextR = new UiRect(r.X, r.Y + r.Height - btnH, r.Width, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x7343u), nextR, Loc.Tr("Next item"), fontSize: 10.5f,
            tooltip: Loc.Tr("Preview another colourisable item")))
        {
            player.FactionWindow.NextDyePreviewItem?.Invoke();
        }
    }

    /// <summary>
    /// Draws subtle inventory grid lines inside <paramref name="slotR"/> matching the item's cell footprint.
    /// </summary>
    static void DrawSlotGrid(KitCanvas canvas, UiRect slotR, int cellsW, int cellsH)
    {
        var lineCol = canvas.Tokens.PlateRimSoft with { W = 0.22f };
        for (int x = 1; x < cellsW; x++)
        {
            float lx = slotR.X + slotR.Width * (x / (float)cellsW);
            canvas.Renderer.Rect(new UiRect(lx, slotR.Y + 1f, 1f, slotR.Height - 2f), lineCol);
        }

        for (int y = 1; y < cellsH; y++)
        {
            float ly = slotR.Y + slotR.Height * (y / (float)cellsH);
            canvas.Renderer.Rect(new UiRect(slotR.X + 1f, ly, slotR.Width - 2f, 1f), lineCol);
        }
    }

    /// <summary>
    /// Synchronizes the picker's working colours from the player faction's saved colour on first open or external change.
    /// </summary>
    void SyncFactionColour(PlayerInterface player)
    {
        string? saved = player.FactionWindow.FactionColour?.Invoke();
        if (_colourInitialized && string.Equals(saved, _syncedFactionColour, StringComparison.Ordinal)) return;

        _colourInitialized = true;
        _syncedFactionColour = saved;
        if (ItemColours.TryParseCustom(saved, out int c1, out int c2))
        {
            _color1 = c1;
            _color2 = c2;
        }
    }

    /// <summary>
    /// Draws the Information ledger (Active Contracts &amp; Upcoming Events) from <paramref name="top"/> to the bottom of <paramref name="r"/>.
    /// </summary>
    static void DrawInformation(KitCanvas canvas, PlayerInterface player, UiRect r, float top, float s)
    {
        float headH = 18f * s;
        float infoHeadY = top + 10f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Information"), new UiRect(r.X, infoHeadY, r.Width, headH), s);

        var infoCardR = new UiRect(r.X, infoHeadY + headH + 4f * s, r.Width, MathF.Max(40f * s, r.Y + r.Height - (infoHeadY + headH + 4f * s)));
        MeitouPanelHelpers.DrawWarmWell(canvas, infoCardR, 4f);

        var (contracts, events) = player.FactionWindow.FactionInfo?.Invoke() ?? ([], []);
        var lines = new List<PlayerInterface.HudLine>(contracts.Count + events.Count + 2);
        if (contracts.Count > 0)
        {
            lines.Add(new(Loc.Tr("---Active Contracts---"), "", PlayerInterface.TitleColour));
            for (int i = 0; i < contracts.Count; i++) lines.Add(FactionWindow.InfoLine(contracts[i]));
        }

        lines.Add(new(Loc.Tr("---Upcoming Events---"), "", PlayerInterface.TitleColour));
        if (events.Count == 0)
            lines.Add(new(Loc.Tr("None"), "", PlayerInterface.GreyColour));
        else
            for (int i = 0; i < events.Count; i++) lines.Add(FactionWindow.InfoLine(events[i]));

        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x7320u), infoCardR, lines, fontSize: 12.5f, rowHeight: 22f, s, onPaper: false);
    }

    #endregion
}
