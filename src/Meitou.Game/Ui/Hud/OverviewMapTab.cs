using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 0 (MAP): interactive world map rendered natively on <see cref="KitCanvas"/> using <c>GUI_Map.dds</c> and <c>Kenshi_MapMarkers</c>
/// from <see cref="WorldMap.BuildNativeFrame"/>, with drag-pan, wheel/button zoom, right-click move orders, live cursor world coordinates,
/// custom shared map pins (private / faction / allies), pinned market outposts, and a bottom control &amp; legend bar.
/// </summary>
internal sealed class OverviewMapTab
{
    #region Constants & Fields

    /// <summary>
    /// Base widget id for custom map pin controls.
    /// </summary>
    const uint PinBaseId = 0x7240u;

    /// <summary>
    /// Last pointer position during a map pan drag; null when not dragging.
    /// </summary>
    Vector2? _panLast;

    /// <summary>
    /// Pointer position where the current left click began (for distinguishing clicks from drags).
    /// </summary>
    Vector2? _leftStart;

    /// <summary>
    /// True while the right mouse button went down inside the map viewport (move order fires on release).
    /// </summary>
    bool _rightPressed;

    /// <summary>
    /// True while armed to place a new custom pin on the next left click over the map.
    /// </summary>
    bool _placingPin;

    /// <summary>
    /// True when the right-side Pins list drawer is expanded inside the map viewport.
    /// </summary>
    bool _pinsDrawerOpen;

    /// <summary>
    /// True when the top-left Map Pin Filters checkbox card is expanded inside the map viewport.
    /// </summary>
    bool _filtersOpen;

    /// <summary>
    /// Active pin draft being created (<c>EditId == -1</c>) or edited (<c>EditId &gt; 0</c>); null when closed.
    /// </summary>
    PinDraft? _draft;

    /// <summary>
    /// Cached geometry and renderer for the server's PvP zone map overlay.
    /// </summary>
    readonly MapPvpZoneOverlay _pvpZoneOverlay = new();

    /// <summary>
    /// Reusable per-frame icon buffer populated by <see cref="WorldMap.BuildNativeFrame"/>.
    /// </summary>
    readonly List<WorldMap.NativeMapIcon> _nativeIcons = [];

    /// <summary>
    /// Reusable per-frame label buffer populated by <see cref="WorldMap.BuildNativeFrame"/>.
    /// </summary>
    readonly List<WorldMap.NativeMapLabel> _nativeLabels = [];

    /// <summary>
    /// Market outpost listing under the pointer this frame (drawn as an icon-grid card above map overlays); null when none is hovered.
    /// </summary>
    Simulation.Trading.MarketOutpostListing? _hoveredMarketListing;

    /// <summary>
    /// Screen bounds of the map marker owning <see cref="_hoveredMarketListing"/>.
    /// </summary>
    UiRect _hoveredMarketAnchor;

    /// <summary>
    /// Mutable editor state for creating or updating a custom map pin.
    /// </summary>
    sealed class PinDraft
    {
        /// <summary>
        /// Existing pin id being edited, or -1 for a new pin.
        /// </summary>
        public int EditId { get; init; } = -1;

        /// <summary>
        /// World X coordinate of the pin.
        /// </summary>
        public float X { get; init; }

        /// <summary>
        /// World Z coordinate of the pin.
        /// </summary>
        public float Z { get; init; }

        /// <summary>
        /// Editable pin name.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Selected sharing scope.
        /// </summary>
        public MapPinScope Scope { get; set; } = MapPinScope.Private;

        /// <summary>
        /// Selected palette colour index.
        /// </summary>
        public int ColourIndex { get; set; }
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the interactive World Map, custom pin editor/drawer overlays, cursor coordinates, and bottom controls bar inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float barH = 34f * s;
        float barGap = 8f * s;
        var mapFrameR = new UiRect(r.X, r.Y, r.Width, MathF.Max(60f, r.Height - barH - barGap));
        var barR = new UiRect(r.X, mapFrameR.Y + mapFrameR.Height + barGap, r.Width, barH);

        MeitouPanelHelpers.DrawWarmWell(canvas, mapFrameR, 4f);
        float inset = 3f * s;
        var viewport = new UiRect(mapFrameR.X + inset, mapFrameR.Y + inset,
            MathF.Max(10f, mapFrameR.Width - inset * 2f), MathF.Max(10f, mapFrameR.Height - inset * 2f));

        var map = player.WorldMap;
        var snapshot = player.Session.CurrentSnapshot;
        bool multiplayer = map.IsMultiplayer(snapshot);
        bool clans = map.IsClans(snapshot);
        bool hasPvpZone = clans && !string.IsNullOrWhiteSpace(snapshot.Rules.PvpZone);
        bool outpostTiers = map.OffersOutpostTiers(snapshot);
        map.BuildNativeFrame(viewport, out var imageBounds, _nativeIcons, _nativeLabels);

        var pinnedMarkets = map.PinnedMarketEntries(snapshot);
        UiRect? drawerR = _pinsDrawerOpen ? ResolveDrawerRect(viewport, s) : null;
        UiRect? editorR = _draft is not null ? ResolveEditorRect(viewport, multiplayer, s) : null;
        UiRect? filtersR = _filtersOpen ? ResolveFiltersRect(viewport, clans, hasPvpZone, outpostTiers, s) : null;
        UiRect? marketsR = !_pinsDrawerOpen && pinnedMarkets.Count > 0
            ? ResolvePinnedMarketsRect(viewport, pinnedMarkets.Count, s)
            : null;

        HandleMapInput(canvas, player, map, viewport, drawerR, editorR, filtersR, marketsR, s);

        var ptr = canvas.Input.Pointer;
        bool overOverlay = OverAnyOverlay(ptr, drawerR, editorR, filtersR, marketsR) || player.ContextMenuWindow.ContextMenuOpen;
        bool showPlacingCursor = _placingPin && !canvas.Input.BlockedByWindow && !overOverlay && viewport.Contains(ptr.X, ptr.Y);
        map.PlacingPinCursor = showPlacingCursor;

        canvas.Renderer.PushClip(viewport);
        DrawMapSurface(canvas, player, imageBounds);
        if (hasPvpZone && map.ShowPvpZone)
            _pvpZoneOverlay.Draw(canvas, map.MapWeather?.Invoke(), snapshot.Rules.PvpZone, imageBounds, viewport, s);
        if (map.ShowRoads) DrawMapRoads(canvas, map, snapshot, imageBounds, viewport, s);
        foreach (var line in map.ModLines())
            DrawPolyline(canvas, line.Points, imageBounds, viewport, line.Width * s, line.Colour);

        canvas.Renderer.Rect(imageBounds, Vector4.Zero, 0f, canvas.Tokens.PlateRim with { W = 0.35f }, 1f);
        DrawMarkers(canvas, player, map, snapshot, viewport, overOverlay, s);
        DrawHubMapBadge(canvas, map, snapshot, imageBounds, viewport, overOverlay, s);
        if (map.ShowPings) DrawMapPingPulses(canvas, map, snapshot, imageBounds, s);
        DrawCursorCoordsBadge(canvas, map, viewport, drawerR, editorR, filtersR, marketsR, s);
        if (_placingPin) DrawPlacingBanner(canvas, viewport, s);
        if (showPlacingCursor) MeitouPanelHelpers.DrawCursorHintPill(canvas, Loc.Tr("+ Pin"), ptr, viewport, s);
        if (filtersR is { } fr) DrawFiltersCard(canvas, player, map, clans, hasPvpZone, outpostTiers, fr, s);
        if (marketsR is { } mr) DrawPinnedMarketsCard(canvas, map, pinnedMarkets, mr, s);
        if (drawerR is { } dr) DrawPinsDrawer(canvas, player, map, snapshot, pinnedMarkets, multiplayer, dr, s);
        if (editorR is { } er && _draft is not null) DrawPinEditorCard(canvas, player, multiplayer, clans, er, s);
        canvas.Renderer.PopClip();

        if (_hoveredMarketListing is { } marketListing)
            MapMarketTooltipCard.Draw(canvas, player, marketListing, _hoveredMarketAnchor, viewport, s);

        DrawBottomBar(canvas, map, snapshot, pinnedMarkets.Count, barR, s);
    }

    /// <summary>
    /// Draws the <c>GUI_Map.dds</c> base texture into <paramref name="imageBounds"/>.
    /// </summary>
    static void DrawMapSurface(KitCanvas canvas, PlayerInterface player, UiRect imageBounds)
    {
        if (player.UiTextures?.TryGetTextureSampled("GUI_Map.dds") is { } tex)
        {
            canvas.Renderer.Texture(tex.Sampled, imageBounds, new Vector4(0f, 0f, 1f, 1f), Vector4.One);
            return;
        }

        canvas.Renderer.Rect(imageBounds, UiTokens.Hex(0x28211b, 1f));
    }

    /// <summary>
    /// Draws the road network (and translucent no-build corridors when <c>--no-road-building</c> is active) over the map surface.
    /// </summary>
    static void DrawMapRoads(KitCanvas canvas, WorldMap map, WorldSnapshot snapshot, UiRect imageBounds, UiRect viewport, float s)
    {
        var roads = map.MapRoads?.Invoke();
        if (roads is null || roads.Count == 0) return;

        float pxPerUnit = imageBounds.Width / (2f * WorldMap.MapExtent);
        float roadThickness = Math.Clamp(imageBounds.Width / 2200f, 1.4f, 3.2f) * s;
        float outlineThickness = roadThickness + 1.5f * s;

        if (snapshot.Rules.NoRoadBuilding)
        {
            for (int r = 0; r < roads.Count; r++)
            {
                float widthPx = MathF.Max(3f * s, (roads.WidthOf(r) + 2f * PlacementRules.RoadBlockMargin) * pxPerUnit);
                DrawPolyline(canvas, roads.PointsOf(r), imageBounds, viewport, widthPx, WorldMap.RoadMarginColour);
            }
        }

        for (int r = 0; r < roads.Count; r++)
            DrawPolyline(canvas, roads.PointsOf(r), imageBounds, viewport, outlineThickness, WorldMap.RoadOutlineColour);

        for (int r = 0; r < roads.Count; r++)
            DrawPolyline(canvas, roads.PointsOf(r), imageBounds, viewport, roadThickness, WorldMap.RoadColour);
    }

    /// <summary>
    /// Draws one polyline of world points clipped to <paramref name="viewport"/> on <paramref name="canvas"/>, simplified to steps of 1.5 pixels.
    /// </summary>
    static void DrawPolyline(
        KitCanvas canvas, ReadOnlySpan<Vector2> points, UiRect imageBounds, UiRect viewport, float thickness, Vector4 colour)
    {
        if (points.Length < 2) return;

        const float minSegSq = 2.25f;
        float pad = thickness * 0.5f + 2f;
        var prev = WorldMap.MapScreen2D(imageBounds, points[0]);
        for (int i = 1; i < points.Length; i++)
        {
            var cur = WorldMap.MapScreen2D(imageBounds, points[i]);
            bool last = i == points.Length - 1;
            if (!last && Vector2.DistanceSquared(prev, cur) < minSegSq) continue;

            if (WorldMap.SegmentTouchesViewport(prev, cur, viewport, pad))
                canvas.Renderer.Line(prev, cur, thickness, colour);

            prev = cur;
        }
    }

    /// <summary>
    /// Draws all marker icons first and then all shadowed place labels in two batched passes so GPU pipelines do not thrash per place, formatting
    /// only the single hovered icon's tooltip on demand.
    /// </summary>
    void DrawMarkers(KitCanvas canvas, PlayerInterface player, WorldMap map, WorldSnapshot snapshot, UiRect viewport, bool overOverlay, float s)
    {
        var textures = player.UiTextures;
        var ptr = canvas.Input.Pointer;
        bool inViewport = !canvas.Input.BlockedByWindow && !overOverlay && viewport.Contains(ptr.X, ptr.Y);
        int hovered = -1;

        for (int i = 0; i < _nativeIcons.Count; i++)
        {
            var icon = _nativeIcons[i];
            DrawMarkerIcon(canvas, player, textures, icon);
            if (inViewport && icon.Tooltip.Kind != WorldMap.NativeTooltipKind.None && icon.Bounds.Contains(ptr.X, ptr.Y))
                hovered = i;
        }

        _hoveredMarketListing = null;
        _hoveredMarketAnchor = default;
        if (hovered >= 0)
        {
            var hitIcon = _nativeIcons[hovered];
            if (WorldMap.ResolveMarketListing(hitIcon, snapshot) is { } marketListing)
            {
                _hoveredMarketListing = marketListing;
                _hoveredMarketAnchor = hitIcon.Bounds;
            }
            else if (map.ResolveTooltip(hitIcon, snapshot) is { Length: > 0 } tipData)
            {
                canvas.Input.HoveredTooltip = tipData;
                canvas.Input.HoveredRect = hitIcon.Bounds;
            }
        }

        float px = 12f * s;
        var shadowColour = new Vector4(0f, 0f, 0f, 0.88f);
        for (int i = 0; i < _nativeLabels.Count; i++)
        {
            var label = _nativeLabels[i];
            float textW = canvas.Renderer.MeasureText(label.Text, px);
            float tx = label.CenterX - textW * 0.5f;
            float ty = label.TopY;
            canvas.Renderer.DrawText(label.Text, tx + 1f, ty + 1f, px, shadowColour, shadow: true);
            canvas.Renderer.DrawText(label.Text, tx, ty, px, label.Colour);
        }
    }

    /// <summary>
    /// Draws the special clickable Hub restoration medallion beside The Hub on the world map; hovering previews progress and clicking opens the
    /// contributor leaderboard from anywhere.
    /// </summary>
    static void DrawHubMapBadge(KitCanvas canvas, WorldMap map, WorldSnapshot snapshot, UiRect imageBounds, UiRect viewport, bool overOverlay, float s)
    {
        if (!map.TryGetHubMapBadge(imageBounds, snapshot, out var badgeR, out var projects) || projects is null) return;
        if (badgeR.X + badgeR.Width < viewport.X || badgeR.X > viewport.X + viewport.Width
            || badgeR.Y + badgeR.Height < viewport.Y || badgeR.Y > viewport.Y + viewport.Height)
            return;

        var t = canvas.Tokens;
        var ptr = canvas.Input.Pointer;
        bool hovered = !canvas.Input.BlockedByWindow && !overOverlay && viewport.Contains(ptr.X, ptr.Y) && badgeR.Contains(ptr.X, ptr.Y);

        float pulse = 0.35f + 0.25f * canvas.Motion.Pulse(0.55f);
        float haloPad = (hovered ? 4.5f : 3f) * s;
        var haloR = new UiRect(badgeR.X - haloPad, badgeR.Y - haloPad, badgeR.Width + haloPad * 2f, badgeR.Height + haloPad * 2f);
        canvas.Renderer.Rect(haloR, t.BrassLight with { W = hovered ? 0.28f : 0.12f }, haloR.Width * 0.5f,
            t.BrassLight with { W = hovered ? 0.85f : pulse }, 1.2f * s);

        var coreFill = hovered ? new Vector4(0.24f, 0.18f, 0.11f, 0.96f) : new Vector4(0.14f, 0.10f, 0.07f, 0.94f);
        var coreRim = projects.Tier >= 5 ? t.Good : hovered ? t.PaperLight : t.BrassLight;
        canvas.Renderer.Rect(badgeR, coreFill, badgeR.Width * 0.5f, coreRim, 1.8f * s);

        string badgeText = projects.Tier >= 5 ? "★" : "T" + projects.Tier;
        canvas.DrawCenteredText(badgeText, badgeR, 11.5f * s, projects.Tier >= 5 ? t.Good : t.PaperLight);

        if (!hovered) return;

        string tip = TooltipRuntime.TitleTag + Loc.Tr("Hub contributions")
            + "\n" + TooltipRuntime.MainTag + Loc.Tr("Tier {1}", projects.Tier) + " (" + projects.Tier + "/5)"
            + "\n" + TooltipRuntime.MainTag + Loc.Tr("Contributing clans {1}", projects.Contributors);
        canvas.Input.HoveredTooltip = tip;
        canvas.Input.HoveredRect = badgeR;
    }

    /// <summary>
    /// Renders one map marker sprite (from <c>Kenshi_MapMarkers</c> or a mod image file) with its colour tint and optional rotation angle.
    /// </summary>
    static void DrawMarkerIcon(KitCanvas canvas, PlayerInterface player, Rendering.Ui.UiTextureStore? textures, in WorldMap.NativeMapIcon icon)
    {
        if (textures is null) return;

        if (icon.Texture is not null)
        {
            if (textures.TryGetTextureSampled(icon.Texture) is { } modTex)
                canvas.Renderer.RotatedTexture(modTex.Sampled, icon.Bounds, new Vector4(0f, 0f, 1f, 1f), icon.Angle, icon.Colour);
            return;
        }

        if (icon.Group is not null
            && textures.TryResolveImageSampled(player.UiResources, "Kenshi_MapMarkers", icon.Group, icon.Group) is { } sprite)
        {
            canvas.Renderer.RotatedTexture(sprite.Sampled, icon.Bounds, sprite.Uv, icon.Angle, icon.Colour);
        }
    }

    /// <summary>
    /// Whether <paramref name="ptr"/> lies inside any open map overlay card or drawer.
    /// </summary>
    static bool OverAnyOverlay(Vector2 ptr, UiRect? drawerR, UiRect? editorR, UiRect? filtersR, UiRect? marketsR) =>
        (drawerR is { } d && d.Contains(ptr.X, ptr.Y))
        || (editorR is { } e && e.Contains(ptr.X, ptr.Y))
        || (filtersR is { } f && f.Contains(ptr.X, ptr.Y))
        || (marketsR is { } m && m.Contains(ptr.X, ptr.Y));

    /// <summary>
    /// Draws a compact dark coordinate readout at the bottom-left of the map viewport whenever the mouse cursor is over the map.
    /// </summary>
    static void DrawCursorCoordsBadge(KitCanvas canvas, WorldMap map, UiRect viewport, UiRect? drawerR, UiRect? editorR, UiRect? filtersR,
        UiRect? marketsR, float s)
    {
        var ptr = canvas.Input.Pointer;
        if (canvas.Input.BlockedByWindow || !viewport.Contains(ptr.X, ptr.Y)) return;
        if (OverAnyOverlay(ptr, drawerR, editorR, filtersR, marketsR)) return;
        if (map.WorldAt(ptr) is not { } world) return;

        string text = WorldMap.FormatCoords(world.X, world.Z);
        float px = 12f * s;
        float padX = 10f * s;
        float padY = 5f * s;
        float w = canvas.Renderer.MeasureText(text, px) + padX * 2f;
        float h = canvas.Renderer.LineHeight(px) + padY * 2f;
        var pill = new UiRect(viewport.X + 10f * s, viewport.Y + viewport.Height - h - 10f * s, w, h);

        canvas.Renderer.Rect(pill, new Vector4(0.08f, 0.06f, 0.05f, 0.86f), 4f, canvas.Tokens.PlateRim with { W = 0.65f }, 1f);
        canvas.Renderer.DrawText(text, pill.X + padX, pill.Y + padY, px, canvas.Tokens.BrassLight);
    }

    /// <summary>
    /// Draws a top-center prompt banner while pin placement mode is active.
    /// </summary>
    static void DrawPlacingBanner(KitCanvas canvas, UiRect viewport, float s)
    {
        string text = Loc.Tr("Click anywhere on the map to place a pin (Right-click to cancel)");
        float px = 12f * s;
        float padX = 14f * s;
        float padY = 6f * s;
        float w = canvas.Renderer.MeasureText(text, px) + padX * 2f;
        float h = canvas.Renderer.LineHeight(px) + padY * 2f;
        var pill = new UiRect(MathF.Round(viewport.X + (viewport.Width - w) * 0.5f), MathF.Round(viewport.Y + 10f * s),
            MathF.Round(w), MathF.Round(h));

        canvas.Plate(pill, 5f, dropShadow: true);
        canvas.Renderer.Rect(pill, Vector4.Zero, 5f * s, canvas.Tokens.BrassLight with { W = 0.45f }, 1f * s);
        canvas.DrawCenteredText(text, pill, px, canvas.Tokens.PaperLight);
    }

    #endregion

    #region Input

    /// <summary>
    /// Handles pan dragging (left or middle button), wheel zooming, pin placement/editing clicks, debug map picking, and right-click move orders,
    /// after the code mods' map input has had each press (<see cref="OwnPresses"/>).
    /// </summary>
    void HandleMapInput(KitCanvas canvas, PlayerInterface player, WorldMap map, UiRect viewport, UiRect? drawerR, UiRect? editorR,
        UiRect? filtersR, UiRect? marketsR, float s)
    {
        var input = canvas.Input;
        var ptr = input.Pointer;
        bool overOverlay = OverAnyOverlay(ptr, drawerR, editorR, filtersR, marketsR) || player.ContextMenuWindow.ContextMenuOpen;
        bool inside = !input.BlockedByWindow && !overOverlay && viewport.Contains(ptr.X, ptr.Y);

        if (!overOverlay)
        {
            float wheel = input.ConsumeWheel(viewport);
            if (MathF.Abs(wheel) > 0.001f) map.MapWheel(ptr, wheel);
        }

        // The pan button from bindings (default Middle; may be any mouse button).
        MouseButton? panButton = PanMapButton(player);
        bool panJustPressed = panButton is { } pb && inside && input.ButtonJustPressed(pb) && !map.ModMapPress(ptr, pb);
        bool panDown = panButton is { } pd && input.ButtonDown(pd);

        var (left, middle, right) = OwnPresses(input, map, ptr, inside);
        if (left && player.AltHeld && player.TacticalPings.Available && map.WorldAt(ptr) is { } pingWorld)
        {
            pingWorld.Y = player.Ground(pingWorld.X, pingWorld.Z);
            player.TacticalPings.BeginDrag(ptr, pingWorld);
            return;
        }

        if (left || middle || panJustPressed)
        {
            _panLast = ptr;
            if (left) _leftStart = ptr;
        }

        if (_panLast is { } prev)
        {
            if (input.LeftDown || input.MiddleDown || panDown)
            {
                var delta = ptr - prev;
                if (delta.LengthSquared() > 0f && !_placingPin) map.PanBy(delta);
                _panLast = ptr;
            }
            else
            {
                if (_leftStart is { } start && left && Vector2.Distance(start, ptr) <= 4f * MathF.Max(1f, s) && inside)
                    HandleMapClick(input, player, map, ptr);
                _panLast = null;
                _leftStart = null;
            }
        }

        if (right && (_placingPin || !map.TryAdminRightDown(ptr))) _rightPressed = true;
        if (_rightPressed && input.RightJustReleased)
        {
            _rightPressed = false;
            if (_placingPin) _placingPin = false;
            else if (inside) map.IssueMoveOrderAt(ptr);
        }
        else if (!input.RightDown)
        {
            _rightPressed = false;
        }
    }

    /// <summary>
    /// The buttons that went down over the map this frame and are the map's own: each press is handed to the code mods first
    /// (<see cref="WorldMap.ModMapPress"/>, as on the Faithful map), and one a mod takes neither pans, picks nor gives a move order.
    /// </summary>
    static (bool Left, bool Middle, bool Right) OwnPresses(KitInput input, WorldMap map, Vector2 ptr, bool inside)
    {
        if (!inside) return default;

        bool Own(bool pressed, MouseButton button) => pressed && !map.ModMapPress(ptr, button);

        return (Own(input.LeftJustPressed, MouseButton.Left), Own(input.MiddleJustPressed, MouseButton.Middle),
            Own(input.RightJustPressed, MouseButton.Right));
    }

    /// <summary>
    /// The mouse button bound to <see cref="InputAction.PanMap"/>, if any: the button that pans the map.
    /// </summary>
    static MouseButton? PanMapButton(PlayerInterface player)
    {
        foreach (var binding in player.Session.Bindings.Get(InputAction.PanMap))
            if (binding.IsMouse) return binding.Button;

        return null;
    }

    /// <summary>
    /// Handles a short left click on the map: opens the Hub contributor leaderboard from The Hub's map emblem, places a new pin (when armed or
    /// Shift-clicked), opens an existing custom pin, offers a place shared in chat as a new pin, or runs debug pick.
    /// </summary>
    void HandleMapClick(KitInput input, PlayerInterface player, WorldMap map, Vector2 ptr)
    {
        if (!_placingPin && !input.ShiftHeld && map.HitTestHubBadge(ptr))
        {
            player.HubWindow.Open(leaderboard: true);
            return;
        }

        if (_placingPin || input.ShiftHeld)
        {
            if (map.WorldAt(ptr) is { } world)
            {
                _placingPin = false;
                _draft = new PinDraft { EditId = -1, X = world.X, Z = world.Z, Name = "", Scope = MapPinScope.Private, ColourIndex = 0 };
            }

            return;
        }

        if (map.HitTestUserPin(ptr) is { } hitPin)
        {
            OpenEditDraft(hitPin);
            return;
        }

        if (map.HitTestChatPlace(ptr) is { } shared)
        {
            _draft = new PinDraft { EditId = -1, X = shared.Place.X, Z = shared.Place.Y, Name = shared.Name };
            return;
        }

        map.TryPickAt(ptr);
    }

    /// <summary>
    /// Opens the pin editor card pre-populated with <paramref name="pin"/>.
    /// </summary>
    void OpenEditDraft(MapPin pin)
    {
        _placingPin = false;
        _draft = new PinDraft
        {
            EditId = pin.Id,
            X = pin.X,
            Z = pin.Z,
            Name = pin.Name,
            Scope = pin.Scope,
            ColourIndex = pin.ColourIndex,
        };
    }

    #endregion

    #region Pin editor & drawer

    /// <summary>
    /// Computes the centered modal card bounds inside <paramref name="viewport"/> for the pin editor.
    /// </summary>
    static UiRect ResolveEditorRect(UiRect viewport, bool multiplayer, float s)
    {
        float w = MathF.Min(340f * s, viewport.Width - 20f * s);
        float h = (multiplayer ? 224f : 190f) * s;
        return new(viewport.X + (viewport.Width - w) * 0.5f, viewport.Y + (viewport.Height - h) * 0.5f, w, h);
    }

    /// <summary>
    /// Computes the right-edge drawer bounds inside <paramref name="viewport"/> for the saved pins list.
    /// </summary>
    static UiRect ResolveDrawerRect(UiRect viewport, float s)
    {
        float w = MathF.Min(290f * s, viewport.Width * 0.42f);
        float pad = 10f * s;
        return new(viewport.X + viewport.Width - w - pad, viewport.Y + pad, w, MathF.Max(80f, viewport.Height - pad * 2f));
    }

    /// <summary>
    /// Draws the inline Map Pin Editor card for creating or updating a custom map pin.
    /// </summary>
    void DrawPinEditorCard(KitCanvas canvas, PlayerInterface player, bool multiplayer, bool clans, UiRect r, float s)
    {
        var draft = _draft!;
        canvas.Plate(r, 5f);

        float pad = 12f * s;
        float x = r.X + pad;
        float w = r.Width - pad * 2f;
        float y = r.Y + pad;

        bool editing = draft.EditId > 0;
        string heading = editing ? Loc.Tr("Edit map pin") : Loc.Tr("New map pin");
        MeitouPanelHelpers.DrawSectionHeader(canvas, heading, new UiRect(x, y, w, 18f * s), s);
        y += 22f * s;

        string coords = WorldMap.FormatCoords(draft.X, draft.Z);
        canvas.Renderer.DrawText(coords, x, y, 11.5f * s, canvas.Tokens.BrassLight);
        y += 20f * s;

        // Name field
        float fieldH = 26f * s;
        canvas.Well(new UiRect(x, y, w, fieldH), 3f);
        var editR = new UiRect(x + 6f * s, y, w - 12f * s, fieldH);
        string shownName = draft.Name.Length > 0 ? draft.Name : "";
        if (canvas.EditableLabel(KitMotion.Id(PinBaseId + 1u), editR, shownName, canEdit: true, fontSize: 12.5f) is { } typed)
            draft.Name = typed;
        if (draft.Name.Length == 0 && canvas.Input.EditingId != KitMotion.Id(PinBaseId + 1u))
        {
            float hy = y + (fieldH - canvas.Renderer.LineHeight(11.5f * s)) * 0.5f;
            canvas.Renderer.DrawText(Loc.Tr("Pin name..."), x + 8f * s, hy, 11.5f * s, canvas.Tokens.GreyedBright);
        }

        y += fieldH + 10f * s;

        // Sharing scope selector is only relevant in multiplayer
        if (multiplayer)
        {
            if (!clans && draft.Scope is MapPinScope.Allies or MapPinScope.Coalition) draft.Scope = MapPinScope.Faction;
            DrawScopeSelector(canvas, draft, clans, new UiRect(x, y, w, 26f * s), s);
            y += 34f * s;
        }
        else
        {
            draft.Scope = MapPinScope.Private;
        }

        // Colour swatches
        DrawColourSelector(canvas, draft, new UiRect(x, y, w, 22f * s), s);
        y += 32f * s;

        // Action buttons: Place/Save, optional Delete, Cancel
        DrawEditorButtons(canvas, player, draft, editing, new UiRect(x, y, w, 28f * s), s);
    }

    /// <summary>
    /// Draws the sharing scope selector buttons (<c>Only me</c>, <c>My faction</c>, and in Clans <c>Allies</c>, <c>Coalition</c>).
    /// </summary>
    static void DrawScopeSelector(KitCanvas canvas, PinDraft draft, bool clans, UiRect r, float s)
    {
        float gap = 5f * s;
        ReadOnlySpan<(MapPinScope Scope, string Label)> scopes = clans
            ?
            [
                (MapPinScope.Private, Loc.Tr("Only me")),
                (MapPinScope.Faction, Loc.Tr("My faction")),
                (MapPinScope.Allies, Loc.Tr("Allies")),
                (MapPinScope.Coalition, Loc.Tr("Coalition")),
            ]
            :
            [
                (MapPinScope.Private, Loc.Tr("Only me")),
                (MapPinScope.Faction, Loc.Tr("My faction")),
            ];
        float btnW = (r.Width - gap * (scopes.Length - 1)) / scopes.Length;

        for (int i = 0; i < scopes.Length; i++)
        {
            var btnR = new UiRect(r.X + i * (btnW + gap), r.Y, btnW, r.Height);
            if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 10u, i), btnR, scopes[i].Label, selected: draft.Scope == scopes[i].Scope,
                fontSize: 10f, uppercase: false))
                draft.Scope = scopes[i].Scope;
        }
    }

    /// <summary>
    /// Draws the 5 selectable colour swatches for a custom map pin.
    /// </summary>
    static void DrawColourSelector(KitCanvas canvas, PinDraft draft, UiRect r, float s)
    {
        float px = 11.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float labelW = canvas.Renderer.DrawText(Loc.Tr("Colour"), r.X, ty, px, canvas.Tokens.GreyedBright);

        float sz = 20f * s;
        float gap = 8f * s;
        float x = r.X + labelW + 12f * s;
        float sy = r.Y + (r.Height - sz) * 0.5f;
        for (int i = 0; i < WorldMap.PinColours.Length; i++)
        {
            var swR = new UiRect(x + i * (sz + gap), sy, sz, sz);
            bool selected = draft.ColourIndex == i;
            var rim = selected ? Vector4.One : canvas.Tokens.PlateRim with { W = 0.65f };
            canvas.Renderer.Rect(swR, WorldMap.PinColours[i], 4f, rim, selected ? 2f : 1f);
            var (_, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(PinBaseId + 20u, i), swR);
            if (clicked) draft.ColourIndex = i;
        }
    }

    /// <summary>
    /// Draws the Place/Save, optional Delete, and Cancel buttons at the bottom of the pin editor card.
    /// </summary>
    void DrawEditorButtons(KitCanvas canvas, PlayerInterface player, PinDraft draft, bool editing, UiRect r, float s)
    {
        float gap = 6f * s;
        if (editing)
        {
            float btnW = (r.Width - gap * 2f) / 3f;
            if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 30u), new UiRect(r.X, r.Y, btnW, r.Height), Loc.Tr("Save"), fontSize: 11f,
                uppercase: false))
            {
                player.Say(new UpdateMapPinCommand(draft.EditId, draft.Name, draft.Scope, draft.ColourIndex) { Tick = player.Session.CommandTick });
                _draft = null;
                return;
            }

            if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 31u), new UiRect(r.X + btnW + gap, r.Y, btnW, r.Height), Loc.Tr("Delete"), danger: true,
                fontSize: 11f, uppercase: false))
            {
                player.Say(new RemoveMapPinCommand(draft.EditId) { Tick = player.Session.CommandTick });
                _draft = null;
                return;
            }

            if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 32u), new UiRect(r.X + (btnW + gap) * 2f, r.Y, r.Width - (btnW + gap) * 2f, r.Height),
                Loc.Tr("Cancel"), fontSize: 11f, uppercase: false))
                _draft = null;
            return;
        }

        float halfW = MathF.Round((r.Width - gap) * 0.5f);
        if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 30u), new UiRect(r.X, r.Y, halfW, r.Height), Loc.Tr("Place pin"), fontSize: 11.5f,
            uppercase: false))
        {
            player.Say(new AddMapPinCommand(draft.Name, draft.X, draft.Z, draft.Scope, draft.ColourIndex) { Tick = player.Session.CommandTick });
            _draft = null;
            return;
        }

        if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 32u), new UiRect(r.X + halfW + gap, r.Y, r.Width - halfW - gap, r.Height),
            Loc.Tr("Cancel"), fontSize: 11.5f, uppercase: false))
            _draft = null;
    }

    /// <summary>
    /// Draws the collapsible Pins drawer listing all visible custom pins and pinned market outposts.
    /// </summary>
    void DrawPinsDrawer(KitCanvas canvas, PlayerInterface player, WorldMap map, WorldSnapshot snapshot,
        List<(Simulation.Trading.MarketOutpostListing Listing, string? ItemName)> marketPins, bool multiplayer, UiRect r, float s)
    {
        canvas.Plate(r, 5f);

        float pad = 10f * s;
        float x = r.X + pad;
        float w = r.Width - pad * 2f;
        float y = r.Y + pad;

        float closeSz = 20f * s;
        var closeR = new UiRect(x + w - closeSz, y, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 40u), closeR, "x", fontSize: 11f, uppercase: false))
        {
            _pinsDrawerOpen = false;
            return;
        }

        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Map pins"), new UiRect(x, y, w - closeSz - 6f * s, closeSz), s);
        y += closeSz + 8f * s;

        var listArea = new UiRect(r.X, y, r.Width, MathF.Max(20f, r.Y + r.Height - y - pad));
        var innerR = new UiRect(x, y, w - 10f * s, MathF.Max(10f, listArea.Height));
        var customPins = snapshot.MapPins;

        if (customPins.Count == 0 && marketPins.Count == 0)
        {
            float px = 11.5f * s;
            string hint = Loc.Tr("No map pins yet. Click '+ Pin' or Shift-click the map to add one.");
            canvas.Renderer.DrawText(canvas.Renderer.FitText(hint, innerR.Width, px), innerR.X, innerR.Y + 4f * s, px, canvas.Tokens.GreyedBright);
            return;
        }

        float rowH = 38f * s;
        int totalRows = customPins.Count + (marketPins.Count > 0 ? marketPins.Count + 1 : 0);
        float contentH = totalRows * rowH;
        ulong scrollId = KitMotion.Id(PinBaseId + 41u);
        float scroll = canvas.Input.Scroll(scrollId, listArea, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 12f * s);

        canvas.Renderer.PushClip(innerR);
        int rowIdx = 0;
        for (int i = 0; i < customPins.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + rowIdx++ * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                DrawCustomPinDrawerRow(canvas, player, map, customPins[i], multiplayer, i, rowR, s);
        }

        if (marketPins.Count > 0)
        {
            var hdrR = new UiRect(innerR.X, innerR.Y - scroll + rowIdx++ * rowH, innerR.Width, rowH);
            if (hdrR.Y + hdrR.Height >= innerR.Y && hdrR.Y <= innerR.Y + innerR.Height)
                MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Pinned markets"), hdrR, s);

            for (int i = 0; i < marketPins.Count; i++)
            {
                var rowR = new UiRect(innerR.X, innerR.Y - scroll + rowIdx++ * rowH, innerR.Width, rowH);
                if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                {
                    var (listing, itemName) = marketPins[i];
                    DrawMarketPinRow(canvas, map, listing, itemName, i, rowR, s, PinBaseId + 0x400u);
                }
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listArea, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws one custom user pin row inside the Pins drawer (click name to center, Edit button, Delete button).
    /// </summary>
    void DrawCustomPinDrawerRow(KitCanvas canvas, PlayerInterface player, WorldMap map, MapPin pin, bool multiplayer, int index, UiRect rowR,
        float s)
    {
        float dot = 9f * s;
        float delW = 24f * s;
        float editW = 44f * s;
        float gap = 4f * s;
        var delR = new UiRect(rowR.X + rowR.Width - delW, rowR.Y + 7f * s, delW, rowR.Height - 14f * s);
        var editR = new UiRect(delR.X - gap - editW, rowR.Y + 7f * s, editW, rowR.Height - 14f * s);

        var focusArea = new UiRect(rowR.X, rowR.Y, MathF.Max(20f, editR.X - gap - rowR.X), rowR.Height);
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(PinBaseId + 0x100u, index), focusArea);
        if (hovered) canvas.Renderer.Rect(focusArea, new Vector4(1f, 1f, 1f, 0.06f), 3f);
        if (clicked) map.CenterOnWorld(new(pin.X, 0f, pin.Z));

        canvas.Renderer.Rect(new UiRect(rowR.X + 2f * s, rowR.Y + 9f * s, dot, dot), WorldMap.PinColourOf(pin.ColourIndex), dot * 0.5f);
        float textX = rowR.X + dot + 8f * s;
        float textW = MathF.Max(10f, focusArea.X + focusArea.Width - textX);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(pin.Name, textW, 12f * s), textX, rowR.Y + 3f * s, 12f * s, canvas.Tokens.Main);

        string coords = WorldMap.FormatCoords(pin.X, pin.Z);
        string sub = multiplayer ? WorldMap.ScopeLabel(pin.Scope) + " · " + coords : coords;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(sub, textW, 10f * s), textX, rowR.Y + 20f * s, 10f * s, canvas.Tokens.GreyedBright);

        if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 0x200u, index), editR, Loc.Tr("Edit"), fontSize: 10f, uppercase: false))
            OpenEditDraft(pin);

        if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 0x300u, index), delR, "x", danger: true, fontSize: 10.5f, uppercase: false))
            player.Say(new RemoveMapPinCommand(pin.Id) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Computes the upper-right Pinned markets card bounds inside <paramref name="viewport"/>.
    /// </summary>
    static UiRect ResolvePinnedMarketsRect(UiRect viewport, int count, float s)
    {
        float pad = 10f * s;
        float w = MathF.Min(260f * s, viewport.Width * 0.36f);
        float rowH = 38f * s;
        float chromeH = pad + 18f * s + 6f * s + pad;
        float maxListH = MathF.Max(rowH, MathF.Min(5f * rowH, viewport.Height * 0.45f));
        float listH = MathF.Min(count * rowH, maxListH);
        return new(viewport.X + viewport.Width - w - pad, viewport.Y + pad, w, chromeH + listH);
    }

    /// <summary>
    /// Draws the upper-right overlay card listing pinned market shops, the item pinned for each, and an Unpin button per row.
    /// </summary>
    static void DrawPinnedMarketsCard(KitCanvas canvas, WorldMap map,
        List<(Simulation.Trading.MarketOutpostListing Listing, string? ItemName)> pinnedMarkets, UiRect r, float s)
    {
        canvas.Plate(r, 5f, dropShadow: true);

        float pad = 10f * s;
        float x = r.X + pad;
        float w = r.Width - pad * 2f;
        float y = r.Y + pad;

        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Pinned markets"), new UiRect(x, y, w, 18f * s), s);
        y += 18f * s + 6f * s;

        float rowH = 38f * s;
        float contentH = pinnedMarkets.Count * rowH;
        var listArea = new UiRect(r.X, y, r.Width, MathF.Max(rowH, r.Y + r.Height - y - pad));
        bool needsScroll = contentH > listArea.Height + 0.5f;
        float innerW = needsScroll ? MathF.Max(20f, w - 10f * s) : w;
        var innerR = new UiRect(x, y, innerW, listArea.Height);

        ulong scrollId = KitMotion.Id(PinBaseId + 0x700u);
        float scroll = needsScroll
            ? canvas.Input.Scroll(scrollId, listArea, contentH, viewHeight: innerR.Height, barPadY: 2f * s, barHitW: 12f * s)
            : 0f;

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < pinnedMarkets.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            var (listing, itemName) = pinnedMarkets[i];
            DrawMarketPinRow(canvas, map, listing, itemName, i, rowR, s, PinBaseId + 0x800u);
        }

        canvas.Renderer.PopClip();
        if (needsScroll) canvas.Scrollbar(scrollId, listArea, contentH, innerR.Height, insetRight: 3f, padY: 2f);
    }

    /// <summary>
    /// Draws one pinned market outpost row (click to center, Unpin button), showing <paramref name="itemName"/> when pinned from an item row or
    /// the owner name otherwise.
    /// </summary>
    static void DrawMarketPinRow(KitCanvas canvas, WorldMap map, Simulation.Trading.MarketOutpostListing listing, string? itemName, int index,
        UiRect rowR, float s, uint baseId)
    {
        float dot = 9f * s;
        float unpinW = 54f * s;
        float gap = 4f * s;
        var unpinR = new UiRect(rowR.X + rowR.Width - unpinW, rowR.Y + 7f * s, unpinW, rowR.Height - 14f * s);
        var focusArea = new UiRect(rowR.X, rowR.Y, MathF.Max(20f, unpinR.X - gap - rowR.X), rowR.Height);

        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(baseId, index), focusArea);
        if (hovered) canvas.Renderer.Rect(focusArea, new Vector4(1f, 1f, 1f, 0.06f), 3f);
        if (clicked) map.CenterOnWorld(listing.Position);

        canvas.Renderer.Rect(new UiRect(rowR.X + 2f * s, rowR.Y + 9f * s, dot, dot), WorldMap.MarketPinColour, dot * 0.5f);
        float textX = rowR.X + dot + 8f * s;
        float textW = MathF.Max(10f, focusArea.X + focusArea.Width - textX);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(listing.OutpostName, textW, 12f * s), textX, rowR.Y + 3f * s, 12f * s,
            canvas.Tokens.BrassLight);
        string sub = !string.IsNullOrEmpty(itemName) ? itemName : listing.OwnerName;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(sub, textW, 10f * s), textX, rowR.Y + 20f * s, 10f * s,
            canvas.Tokens.GreyedBright);

        if (canvas.ForgedButton(KitMotion.Id(baseId + 0x100u, index), unpinR, Loc.Tr("Unpin"), fontSize: 10f, uppercase: false))
            map.ToggleMarketOutpostPin(listing);
    }

    #endregion

    #region Bottom bar & helpers

    /// <summary>
    /// Draws the bottom parchment legend strip flanked by Center, + Pin, Pins drawer toggle, Filters, Roads, Zoom Out, and Zoom In buttons.
    /// </summary>
    void DrawBottomBar(KitCanvas canvas, WorldMap map, WorldSnapshot snapshot, int marketPinCount, UiRect barR, float s)
    {
        float gap = 6f * s;
        float centerW = 82f * s;
        float addPinW = 72f * s;
        float pinsW = 76f * s;
        float filtersW = 72f * s;
        float roadsW = 72f * s;
        float zoomW = 34f * s;

        var centerR = new UiRect(barR.X, barR.Y, centerW, barR.Height);
        if (canvas.ForgedButton(KitMotion.Id(0x7200u, 0), centerR, Loc.Tr("Center"), fontSize: 11.5f))
            map.MapAction("MapCenterButton");

        var addPinR = new UiRect(centerR.X + centerR.Width + gap, barR.Y, addPinW, barR.Height);
        string pinTip = Loc.Tr("Place a custom map pin (or Shift-click anywhere on the map).");
        if (canvas.ForgedButton(KitMotion.Id(0x7200u, 3), addPinR, Loc.Tr("+ Pin"), selected: _placingPin, fontSize: 11f, uppercase: false,
            tooltip: pinTip))
        {
            _placingPin = !_placingPin;
            if (_placingPin) _draft = null;
        }

        int pinCount = snapshot.MapPins.Count + marketPinCount;
        string pinsCaption = pinCount > 0 ? Loc.Tr("Pins ({1})", pinCount) : Loc.Tr("Pins");
        var pinsR = new UiRect(addPinR.X + addPinR.Width + gap, barR.Y, pinsW, barR.Height);
        if (canvas.ForgedButton(KitMotion.Id(0x7200u, 4), pinsR, pinsCaption, selected: _pinsDrawerOpen, fontSize: 11f, uppercase: false))
            _pinsDrawerOpen = !_pinsDrawerOpen;

        var filtersR = new UiRect(pinsR.X + pinsR.Width + gap, barR.Y, filtersW, barR.Height);
        string filtersTip = map.IsClans(snapshot)
            ? Loc.Tr("Toggle map layers and pin categories (own, coalition, allies, other players, custom pins, pings, roads).")
            : Loc.Tr("Toggle map layers and pin categories (own, custom pins, pings, roads).");
        if (canvas.ForgedButton(KitMotion.Id(0x7200u, 5), filtersR, Loc.Tr("Filters"), selected: _filtersOpen, fontSize: 11f, uppercase: false,
            tooltip: filtersTip))
            _filtersOpen = !_filtersOpen;

        var roadsR = new UiRect(filtersR.X + filtersR.Width + gap, barR.Y, roadsW, barR.Height);
        if (canvas.ForgedButton(KitMotion.Id(0x7200u, 6), roadsR, Loc.Tr("Roads"), selected: map.ShowRoads, fontSize: 11f, uppercase: false,
            tooltip: Loc.Tr("Show or hide the road network on the map.")))
            map.ShowRoads = !map.ShowRoads;

        var zoomInR = new UiRect(barR.X + barR.Width - zoomW, barR.Y, zoomW, barR.Height);
        var zoomOutR = new UiRect(zoomInR.X - gap - zoomW, barR.Y, zoomW, barR.Height);
        if (canvas.ForgedButton(KitMotion.Id(0x7200u, 1), zoomOutR, "-", fontSize: 14f, uppercase: false))
            map.MapAction("MapZoomOutButton");
        if (canvas.ForgedButton(KitMotion.Id(0x7200u, 2), zoomInR, "+", fontSize: 14f, uppercase: false))
            map.MapAction("MapZoomInButton");

        float legendX = roadsR.X + roadsR.Width + gap;
        float legendW = zoomOutR.X - gap - legendX;
        if (legendW < 100f * s) return;

        var legendR = new UiRect(legendX, barR.Y, legendW, barR.Height);
        MeitouPanelHelpers.DrawWarmWell(canvas, legendR, 4f);

        bool clans = map.IsClans(snapshot);
        float x = legendR.X + 12f * s;
        float px = 11.5f * s;
        float ty = legendR.Y + (legendR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        DrawLegendSwatch(canvas, ref x, legendR, ty, px, WorldMap.PlayerColour, Loc.Tr("Player"), s,
            Loc.Tr("Your own characters and outposts."));
        if (map.IsMultiplayer(snapshot))
        {
            DrawLegendSwatch(canvas, ref x, legendR, ty, px, WorldMap.MemberColour, Loc.Tr("Member"), s,
                Loc.Tr("Characters in your faction controlled by other players."));
            if (clans)
                DrawLegendSwatch(canvas, ref x, legendR, ty, px, WorldMap.CoalitionColour, Loc.Tr("Coalition"), s,
                    Loc.Tr("Temporary coalition mates. Their online characters appear across the entire map."));
        }

        string allyTip = clans
            ? Loc.Tr("Player factions with a permanent alliance treaty (shown map-wide), allied NPC factions (relation 50+), and hired mercenaries.")
            : Loc.Tr("Allied NPC factions (relation 50+) and hired mercenary squads.");
        string neutralTip = clans
            ? Loc.Tr("Neutral NPC factions, and nearby non-allied players within your loaded range.")
            : Loc.Tr("Neutral NPC factions and towns.");
        string enemyTip = clans
            ? Loc.Tr("Hostile factions, enemy raids, and downed allies.")
            : Loc.Tr("Hostile factions and enemy raids.");

        DrawLegendSwatch(canvas, ref x, legendR, ty, px, WorldMap.AllyColour, Loc.Tr("Ally"), s, allyTip);
        DrawLegendSwatch(canvas, ref x, legendR, ty, px, WorldMap.NeutralColour, Loc.Tr("Neutral"), s, neutralTip);
        DrawLegendSwatch(canvas, ref x, legendR, ty, px, WorldMap.EnemyColour, Loc.Tr("Enemy"), s, enemyTip);

        string hint = Loc.Tr("Shift-click to pin | Right-click to move");
        float hintW = canvas.Renderer.MeasureText(hint, 11f * s);
        float rightEdge = legendR.X + legendR.Width - 12f * s;
        if (rightEdge - hintW > x + 12f * s)
        {
            float hy = legendR.Y + (legendR.Height - canvas.Renderer.LineHeight(11f * s)) * 0.5f;
            canvas.Renderer.DrawText(hint, rightEdge - hintW, hy, 11f * s, canvas.Tokens.GreyedBright);
        }
    }

    /// <summary>
    /// Draws a single colour dot + label inside the map legend strip, showing <paramref name="tooltip"/> on hover.
    /// </summary>
    static void DrawLegendSwatch(KitCanvas canvas, ref float x, UiRect barR, float ty, float px, Vector4 colour, string label, float s,
        string? tooltip = null)
    {
        float startX = x;
        float dot = 8f * s;
        float textW = canvas.Renderer.MeasureText(label, px);
        float endX = startX + dot + 5f * s + textW;
        bool hovered = false;
        if (!string.IsNullOrEmpty(tooltip))
        {
            var hitR = new UiRect(startX - 3f * s, barR.Y, endX - startX + 6f * s, barR.Height);
            hovered = canvas.Input.Hovers(hitR);
            if (hovered) canvas.Input.SetTooltip(hitR, tooltip);
        }

        float dy = barR.Y + (barR.Height - dot) * 0.5f;
        canvas.Renderer.Rect(new UiRect(startX, dy, dot, dot), colour, dot * 0.5f, canvas.Tokens.PlateRim with { W = 0.6f }, 1f);
        canvas.Renderer.DrawText(label, startX + dot + 5f * s, ty, px, hovered ? canvas.Tokens.BrassLight : canvas.Tokens.Main);
        x = endX + 14f * s;
    }

    /// <summary>
    /// Computes the top-left Map Pin Filters card bounds inside <paramref name="viewport"/>, with the outposts section when
    /// <paramref name="outpostTiers"/> is set.
    /// </summary>
    static UiRect ResolveFiltersRect(UiRect viewport, bool clans, bool hasPvpZone, bool outpostTiers, float s)
    {
        int rows = (clans ? 8 : 5) + (hasPvpZone ? 1 : 0) + (outpostTiers ? WorldMap.OutpostTiers.Length : 0);
        float w = 186f * s;
        float h = 34f * s + (outpostTiers ? 24f * s : 0f) + rows * 25f * s + 10f * s;
        return new(viewport.X + 10f * s, viewport.Y + 10f * s, w, h);
    }

    /// <summary>
    /// Draws the collapsible Map Pin Filters checkbox card inside the map viewport, with the outposts section when
    /// <paramref name="outpostTiers"/> is set (<see cref="WorldMap.OffersOutpostTiers"/>).
    /// </summary>
    void DrawFiltersCard(KitCanvas canvas, PlayerInterface player, WorldMap map, bool clans, bool hasPvpZone, bool outpostTiers, UiRect r,
        float s)
    {
        canvas.Plate(r, 5f, dropShadow: true);
        float pad = 10f * s;
        float x = r.X + pad;
        float w = r.Width - pad * 2f;
        float y = r.Y + pad;

        float closeSz = 18f * s;
        if (canvas.ForgedButton(KitMotion.Id(PinBaseId + 0x600u), new UiRect(x + w - closeSz, y, closeSz, closeSz), "x", fontSize: 10.5f,
            uppercase: false))
        {
            _filtersOpen = false;
            return;
        }

        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Pin filters"), new UiRect(x, y, w - closeSz - 6f * s, closeSz), s);
        y += closeSz + 8f * s;

        int idx = 0;
        map.ShowOwnPins = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.PlayerColour, Loc.Tr("Own characters"), map.ShowOwnPins, s,
            tooltip: Loc.Tr("Your own characters and outposts."));
        if (clans)
        {
            map.ShowCoalitionPins = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.CoalitionColour, Loc.Tr("Coalition"),
                map.ShowCoalitionPins, s,
                tooltip: Loc.Tr("Temporary coalition mates. Their online characters appear across the entire map."));
            map.ShowAllyPins = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.AllyColour, Loc.Tr("Allies"), map.ShowAllyPins, s,
                tooltip: Loc.Tr("Player factions with a permanent alliance treaty (shown map-wide), allied NPC factions (relation 50+), and hired mercenaries."));
            map.ShowOtherPlayerPins = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.NeutralColour, Loc.Tr("Other players"),
                map.ShowOtherPlayerPins, s,
                tooltip: Loc.Tr("Non-allied player factions. Only shown while within your loaded range."));
        }

        map.ShowCustomPins = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.MarketPinColour, Loc.Tr("Custom pins"), map.ShowCustomPins,
            s);
        map.ShowPings = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.EnemyColour, Loc.Tr("Tactical pings"), map.ShowPings, s);
        if (hasPvpZone)
            map.ShowPvpZone = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.PvpZoneBorderColour, Loc.Tr("PvP zone"),
                map.ShowPvpZone, s);
        map.ShowRoads = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.RoadColour, Loc.Tr("Roads"), map.ShowRoads, s);
        bool worldRoads = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.RoadColour, Loc.Tr("World roads"), player.ShowWorldRoads, s);
        if (worldRoads != player.ShowWorldRoads)
        {
            player.ShowWorldRoads = worldRoads;
            if (player.HudComposer?.Config is { } cfg)
            {
                cfg.ShowWorldRoads = worldRoads;
                cfg.Save();
            }
        }

        if (!outpostTiers) return;

        y += 6f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Outposts"), new UiRect(x, y, w, 16f * s), s);
        y += 18f * s;

        for (int i = 0; i < WorldMap.OutpostTiers.Length; i++)
        {
            var (tier, group) = WorldMap.OutpostTiers[i];
            bool shown = map.ShowsOutpostTier(tier);
            bool next = DrawFilterRow(canvas, player, ref y, x, w, idx++, WorldMap.PlayerColour, Loc.Tr("Tier {1}", tier), shown, s, group);
            if (next != shown) map.ToggleOutpostTier(tier);
        }
    }

    /// <summary>
    /// Draws one colour-dot (or map marker sprite when <paramref name="iconGroup"/> is set) + label + <see cref="KitCanvas.TickBox"/> filter row
    /// and returns its toggled state.
    /// </summary>
    static bool DrawFilterRow(KitCanvas canvas, PlayerInterface player, ref float y, float x, float w, int index, Vector4 dotCol, string label,
        bool current, float s, string? iconGroup = null, string? tooltip = null)
    {
        float rowH = 25f * s;
        float tickSz = 19f * s;
        if (!string.IsNullOrEmpty(tooltip))
        {
            var rowR = new UiRect(x, y, w, rowH);
            if (canvas.Input.Hovers(rowR)) canvas.Input.SetTooltip(rowR, tooltip);
        }
        float leadW = 8f * s;
        if (iconGroup is not null
            && player.UiTextures?.TryResolveImageSampled(player.UiResources, "Kenshi_MapMarkers", iconGroup, iconGroup) is { } sprite)
        {
            float box = 16f * s;
            float fit = box / MathF.Max(1f, MathF.Max(sprite.Width, sprite.Height));
            float iw = sprite.Width * fit;
            float ih = sprite.Height * fit;
            var iconR = new UiRect(x + (box - iw) * 0.5f, y + (rowH - ih) * 0.5f, iw, ih);
            canvas.Renderer.Texture(sprite.Sampled, iconR, sprite.Uv, dotCol with { W = current ? 1f : 0.45f });
            leadW = box;
        }
        else
        {
            float dot = 8f * s;
            canvas.Renderer.Rect(new UiRect(x, y + (rowH - dot) * 0.5f, dot, dot), dotCol, dot * 0.5f);
        }

        float px = 11.5f * s;
        float ty = y + (rowH - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(label, x + leadW + 7f * s, ty, px, current ? canvas.Tokens.Main : canvas.Tokens.GreyedBright);

        var tickR = new UiRect(x + w - tickSz, y + (rowH - tickSz) * 0.5f, tickSz, tickSz);
        if (canvas.TickBox(KitMotion.Id(PinBaseId + 0x610u, index), tickR, current)) current = !current;
        y += rowH;
        return current;
    }

    /// <summary>
    /// Draws animated expanding pulse rings around active tactical pings on the Meitou World Map.
    /// </summary>
    static void DrawMapPingPulses(KitCanvas canvas, WorldMap map, WorldSnapshot snapshot, UiRect imageBounds, float s)
    {
        var pings = snapshot.ActivePings;
        if (pings.Count == 0) return;

        double nowSec = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        for (int i = 0; i < pings.Count; i++)
        {
            var ping = pings[i];
            if (ping.ExpiresTick <= snapshot.Tick) continue;
            if (map.ScreenPointOf(new Vector3(ping.X, ping.Y, ping.Z), imageBounds) is not { } pt) continue;

            var col = WorldMap.PingColour(ping.Kind);
            float phase = (float)((nowSec * 1.1 + i * 0.27) % 1.0);
            float radius = (8f + phase * 22f) * s;
            float alpha = (1f - phase) * 0.85f;
            var ringR = new UiRect(pt.X - radius, pt.Y - radius, radius * 2f, radius * 2f);
            canvas.Renderer.Rect(ringR, Vector4.Zero, radius, col with { W = alpha }, 2f * s);
        }
    }

    #endregion
}
