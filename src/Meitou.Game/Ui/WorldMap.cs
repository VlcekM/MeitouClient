using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Host.Input;
using Meitou.Game.Multiplayer;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Towns;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// How a town's faction stands to the player, for its map colour.
/// </summary>
public enum MapStanding
{
    /// <summary>
    /// Neither ally nor enemy (also an unexplored town).
    /// </summary>
    Neutral,

    /// <summary>
    /// An ally of the player's faction.
    /// </summary>
    Ally,

    /// <summary>
    /// Relations of -30 or less.
    /// </summary>
    Enemy,

    /// <summary>
    /// The player's own faction.
    /// </summary>
    Player,
}

/// <summary>
/// A town's faction as the map shows it: its name, the player's relation to it, the standing and whether it is <c>not real</c> (wildlife: a nest, not
/// a camp).
/// </summary>
public readonly record struct MapFaction(string Name, float Relation, MapStanding Standing, bool Wildlife);

/// <summary>
/// The world map's filter checkboxes, kept in <c>meitou.user.json</c> (<see cref="Host.UserConfig.MapFilters"/>).
/// </summary>
sealed class MapFilterSettings
{
    /// <summary>
    /// Whether the viewer's own character pins show on the map.
    /// </summary>
    public bool ShowOwnPins { get; set; } = true;

    /// <summary>
    /// Whether live coalition mate player pins show on the map.
    /// </summary>
    public bool ShowCoalitionPins { get; set; } = true;

    /// <summary>
    /// Whether live permanent ally player pins show on the map.
    /// </summary>
    public bool ShowAllyPins { get; set; } = true;

    /// <summary>
    /// Whether other visible human factions' player pins show on the map.
    /// </summary>
    public bool ShowOtherPlayerPins { get; set; } = true;

    /// <summary>
    /// Whether custom user pins and pinned market outposts show on the map.
    /// </summary>
    public bool ShowCustomPins { get; set; } = true;

    /// <summary>
    /// Whether active tactical pings show on the map.
    /// </summary>
    public bool ShowPings { get; set; } = true;

    /// <summary>
    /// Whether the server's PvP zone red overlay shows on the map (on by default when a PvP zone is configured).
    /// </summary>
    public bool ShowPvpZone { get; set; } = true;

    /// <summary>
    /// Whether the world road network shows on the map (and no-build corridors when <c>--no-road-building</c> is active).
    /// </summary>
    public bool ShowRoads { get; set; }

    /// <summary>
    /// Bitmask of visible other factions' player outpost tiers (bits 0..3 for tiers 0..3); defaults to only tier 3.
    /// </summary>
    public int OutpostTierMask { get; set; } = 1 << WorldMap.MaxOutpostTier;

    /// <summary>
    /// Returns a copy of these filter settings.
    /// </summary>
    public MapFilterSettings Copy() => (MapFilterSettings)MemberwiseClone();
}

/// <summary>
/// The world map (Overview's MAP tab), after the original's MapScreen (docs/game/ui-screens.md "Map").
/// </summary>
sealed class WorldMap(PlayerInterface player)
{
    #region View and input

    /// <summary>
    /// The map image's pan and zoom inside the viewport (fits the whole map at the least zoom).
    /// </summary>
    readonly UiMapView _mapView = new() { FitWhole = true };

    /// <summary>
    /// The MapImage slot's visible rectangle on screen, from the last layout; empty while the overview has no map.
    /// </summary>
    UiRect _mapViewport;

    /// <summary>
    /// Where the pointer was at the last pan step while a button drags the map; null when not panning.
    /// </summary>
    internal Vector2? MapDrag;

    /// <summary>
    /// <see cref="MapRightPressed"/>: the right button went down over the map (a move order on release). <see cref="MapShown"/>: the Map tab was
    /// open last frame.
    /// </summary>
    internal bool MapRightPressed, MapShown;

    /// <summary>
    /// Whether <see cref="FocusWorldPosition"/> centred the map while it was closed, so <see cref="UpdateMap"/> keeps that centre on open instead of
    /// snapping to the camera.
    /// </summary>
    bool _focusedOnOpen;

    /// <summary>
    /// The world point of the last move order given on the map, where the movement marker stands.
    /// </summary>
    Vector3 _movementMarker;

    /// <summary>
    /// The <see cref="Stopwatch"/> timestamp the movement marker shows until (0: hidden).
    /// </summary>
    long _movementMarkerUntil;

    /// <summary>
    /// Where the left button went down on the map, for <see cref="MapPickUp"/>'s click test; null when not pressed.
    /// </summary>
    Vector2? _mapPickFrom;

    /// <summary>
    /// How far (pixels at UI scale 1) the pointer may move between press and release for a map pick to count as a click.
    /// </summary>
    const float MapPickSlop = 4;

    /// <summary>
    /// Half the world's width in units (<see cref="MapPoint"/>).
    /// </summary>
    internal const float MapExtent = 147456;

    /// <summary>
    /// <see cref="MapCanvas"/>: the map canvas's size in pixels. <see cref="MovementMarkerSeconds"/>: how long the movement marker shows.
    /// <see cref="NestShowRange"/>: how near a player character must be for a nest to show (units).
    /// </summary>
    const float MapCanvas = 4096, MovementMarkerSeconds = 3, NestShowRange = 3258;

    /// <summary>
    /// Debug (the F10 tool "Teleport on map"): while set, a left click on the map (a press and release within <see cref="MapPickSlop"/> pixels,
    /// scaled up with the UI, so panning still works) calls it with the world point (X, Z; Y 0). With <see cref="MapPickSticky"/> (the menu's toggle)
    /// it stays set, whether the map is open or not; otherwise the click clears it, and closing the Map tab does too.
    /// </summary>
    public Action<Vector3>? MapPick { get; private set; }

    /// <summary>
    /// Whether <see cref="MapPick"/> stays armed after a click and while the map is closed (set by <see cref="ArmMapPick"/>).
    /// </summary>
    public bool MapPickSticky { get; private set; }

    /// <summary>
    /// Whether the world position (x, z) <paramref name="world"/> lies within the map image (<see cref="MapPoint"/>).
    /// </summary>
    internal static bool OnMap(Vector2 world) => MathF.Abs(world.X) <= MapExtent && MathF.Abs(world.Y) <= MapExtent;

    /// <summary>
    /// The map image spans the world's 294912 units with world (0, 0) at its centre, +X right and +Z down (Verified: GUI_Map.dds against the placed
    /// towns). A world position's point on the map, 0..1 each way.
    /// </summary>
    internal static Vector2 MapPoint(Vector3 world) => new((world.X + MapExtent) / (2 * MapExtent), (world.Z + MapExtent) / (2 * MapExtent));

    /// <summary>
    /// A map point (0..1 each way) as a world position on the ground plane (y 0).
    /// </summary>
    static Vector3 MapWorld(Vector2 normalized) => new(normalized.X * 2 * MapExtent - MapExtent, 0, normalized.Y * 2 * MapExtent - MapExtent);

    /// <summary>
    /// The UI scale (<see cref="PlayerInterface.UiScale"/>).
    /// </summary>
    float UiScale => player.UiScale;

    /// <summary>
    /// Whether the overview shows its Map tab now (the F10 map-teleport hint reads it).
    /// </summary>
    public bool MapTabShown => MapTabOpen;

    /// <summary>
    /// The overview is open on its Map tab (tab 0) and the interface shows.
    /// </summary>
    bool MapTabOpen => !Hud.HudComposer.HardHidden(player) && player.FaithfulScreens.IsOpen("overview")
        && player.FaithfulScreens.GetTab("overview", "TabsMain") == 0;

    /// <summary>
    /// Whether <paramref name="p"/> is over the map viewport of the open Map tab, with no modal window up.
    /// </summary>
    bool OverMap(Vector2 p) => MapTabOpen && _mapViewport.Contains(p.X, p.Y) && !player.FaithfulScreens.HasModal;

    /// <summary>
    /// The original's map scale: on-screen pixels per pixel of the 4096 canvas. The least fits the whole map, the most is 1.5 x the UI scale.
    /// </summary>
    float MapScale => _mapView.Size(_mapViewport) / MapCanvas;

    /// <summary>
    /// The map scale at which the whole map fits the viewport.
    /// </summary>
    float MapMinScale => Math.Min(_mapViewport.Width, _mapViewport.Height) / MapCanvas;

    /// <summary>
    /// 0 below 0.4 x the UI scale (no characters or labels, small towns), 1 to 0.75 x, else 2.
    /// </summary>
    int MapZoomLevel => MapScale < 0.4f * UiScale ? 0 : MapScale <= 0.75f * UiScale ? 1 : 2;

    /// <summary>
    /// The map as last drawn for the code mods (<see cref="UiWorldMapView"/>); null while it does not show.
    /// </summary>
    internal UiWorldMapView? ModView { get; private set; }

    /// <summary>
    /// Left or middle button (<paramref name="button"/>): pans; a press on a code mod's control over the map is left to its screen, and a code mod
    /// may take the press first (<see cref="ModMapPress"/>).
    /// </summary>
    internal bool MapPointerDown(Vector2 p, MouseButton button)
    {
        if (!OverMap(p) || OverMapControl(p)) return false;
        if (ModMapPress(p, button)) return true;

        if (button == MouseButton.Left && player.AltHeld && player.TacticalPings.Available && WorldAt(p) is { } pingWorld)
        {
            pingWorld.Y = player.Ground(pingWorld.X, pingWorld.Z);
            player.TacticalPings.BeginDrag(p, pingWorld);
            return true;
        }

        MapDrag = p;
        _mapPickFrom = p;
        return true;
    }

    /// <summary>
    /// Arms <see cref="MapPick"/> without opening the map, for every click until <see cref="DisarmMapPick"/> (the toggle "Teleport on map").
    /// </summary>
    public void ArmMapPick(Action<Vector3> pick)
    {
        MapPick = pick;
        MapPickSticky = true;
    }

    /// <summary>
    /// Disarms <see cref="MapPick"/>.
    /// </summary>
    public void DisarmMapPick()
    {
        MapPick = null;
        MapPickSticky = false;
    }

    /// <summary>
    /// A short left click on the Faithful map picks a debug target, places a pin with Shift or edits a clicked pin.
    /// </summary>
    internal void MapPickUp(Vector2 p, bool shift)
    {
        var from = _mapPickFrom;
        _mapPickFrom = null;
        if (from is not { } start || Vector2.Distance(start, p) > MapPickSlop * MathF.Max(1, UiScale) || !OverMap(p)) return;
        if (HitTestHubBadge(p))
        {
            player.HubWindow.Open(leaderboard: true);
            return;
        }
        if (TryPickAt(p) || !FaithfulPinsEnabled(IsMultiplayer(player.Session.CurrentSnapshot))) return;

        if (shift && WorldAt(p) is { } world) PromptNewPin(world);
        else if (ShowCustomPins && HitTestUserPin(p) is { } pin) PromptEditPin(pin);
    }

    /// <summary>
    /// Names and colours a private pin using the Faithful text dialog.
    /// </summary>
    void PromptNewPin(Vector3 world)
    {
        var palette = new Title.MessagePalette(PinColours, 0);
        player.PromptText(Loc.Tr("New map pin"), FormatCoords(world.X, world.Z), Loc.Tr("Pin name..."), "", MapPinStore.MaxNameLength,
            name => player.Say(new AddMapPinCommand(name, world.X, world.Z, MapPinScope.Private, palette.Selected) { Tick = player.Session.CommandTick }),
            Loc.Tr("Place pin"), Loc.Tr("Cancel"), palette: palette);
    }

    /// <summary>
    /// Renames, recolours or removes a pin while preserving its sharing scope.
    /// </summary>
    void PromptEditPin(MapPin pin)
    {
        var palette = new Title.MessagePalette(PinColours, pin.ColourIndex);
        player.PromptText(Loc.Tr("Edit map pin"), FormatCoords(pin.X, pin.Z), Loc.Tr("Pin name..."), pin.Name, MapPinStore.MaxNameLength,
            name => player.Say(new UpdateMapPinCommand(pin.Id, name, pin.Scope, palette.Selected) { Tick = player.Session.CommandTick }),
            Loc.Tr("Save"), Loc.Tr("Cancel"),
            (Loc.Tr("Delete"), () => player.Say(new RemoveMapPinCommand(pin.Id) { Tick = player.Session.CommandTick })), palette);
    }

    /// <summary>
    /// A pointer move while the map is dragged: pans it; false when no drag is under way.
    /// </summary>
    internal bool MapPointerMove(Vector2 p)
    {
        if (MapDrag is not { } previous) return false;

        _mapView.Pan(_mapViewport, p - previous);
        MapDrag = p;
        return true;
    }

    /// <summary>
    /// The right button starts the admin map context menu when a server admin has characters selected (<see cref="TryAdminRightDown"/>);
    /// otherwise it waits for release (<see cref="MapRightUp"/>).
    /// </summary>
    internal bool MapRightDown(Vector2 p)
    {
        if (!OverMap(p) || OverMapControl(p)) return false;
        if (ModMapPress(p, MouseButton.Right)) return true;
        if (TryAdminRightDown(p)) return true;

        MapRightPressed = true;
        return true;
    }

    /// <summary>
    /// For a multiplayer server admin with characters selected, starts a right-click hold on the map at <paramref name="p"/>: a quick release
    /// moves the selection there, while holding opens a context menu with Move Here and Teleport (Admin only).
    /// </summary>
    internal bool TryAdminRightDown(Vector2 p)
    {
        if (!player.IsServerAdmin || player.SelectedIds().Count == 0 || !_mapViewport.Contains(p.X, p.Y)) return false;

        var at = ClampedMapWorld(p);
        return player.ContextMenuWindow.ContextPressOn(p, Build, () => IssueMoveOrderWorld(at));

        ContextMenuWindow.ContextMenu? Build(Vector2 menuAt)
        {
            if (!player.IsServerAdmin || player.SelectedIds().Count == 0) return null;

            List<(string Caption, Action Give)> verbs =
            [
                (ContextMenuWindow.MapMoveHereCaption, () => IssueMoveOrderWorld(at)),
                ContextMenuWindow.AdminVerb(ContextMenuWindow.AdminTeleportCaption, () => TeleportSelectedTo(at)),
            ];
            return new ContextMenuWindow.ContextMenu(FormatCoords(at.X, at.Z), menuAt, verbs);
        }
    }

    /// <summary>
    /// Whether a filter or a code mod's control takes the press at <paramref name="p"/>.
    /// </summary>
    bool OverMapControl(Vector2 p) =>
        player.FaithfulScreens.HitTest(p) is { } hit
        && (hit.Control.Properties.ContainsKey(ScreenControls.OwnerProperty) || hit.Control.Name.StartsWith("MapFilter", StringComparison.Ordinal));

    /// <summary>
    /// A press over the map handed to the code mods (<see cref="UiRegistration.AddMapInput"/>), from the Faithful map's pointer path and the
    /// Meitou map tab's (<see cref="Hud.OverviewMapTab"/>): true when one took it.
    /// </summary>
    internal bool ModMapPress(Vector2 p, MouseButton button)
    {
        if (!player.HasModMapInput || ModView is not { } view) return false;

        return player.ModMapInput(new UiMapInput(UiMapInputKind.Press, view, player.Session.CurrentSnapshot, () => player.Session.CommandTick,
            player.Say)
        {
            Button = button, Point = p, Shift = player.SlowModifier, Ctrl = player.CtrlHeld, Alt = player.AltHeld,
            Typing = player.FaithfulScreens.HasKeyboardFocus,
        });
    }

    /// <summary>
    /// A key while the map shows, handed to the code mods: true when one took it.
    /// </summary>
    internal bool ModMapKey(Key key, bool ctrl, bool shift)
    {
        if (!player.HasModMapInput || !MapTabOpen || ModView is not { } view) return false;

        return player.ModMapInput(new UiMapInput(UiMapInputKind.Key, view, player.Session.CurrentSnapshot, () => player.Session.CommandTick, player.Say)
        {
            Key = key, Point = player.Mouse, Shift = shift, Ctrl = ctrl, Alt = player.AltHeld, Typing = player.FaithfulScreens.HasKeyboardFocus,
        });
    }

    /// <summary>
    /// The map stopped showing: the code mods hear it.
    /// </summary>
    void ModMapClosed()
    {
        ModView = null;
        if (!player.HasModMapInput) return;

        player.ModMapInput(new UiMapInput(UiMapInputKind.Closed, null, player.Session.CurrentSnapshot, () => player.Session.CommandTick, player.Say));
    }

    /// <summary>
    /// A move order for the selection to the world point under the cursor (clamped to the map), its height the ground's but at least 100. Shift does
    /// not queue, as in the original; the movement marker shows for 3 s.
    /// </summary>
    internal bool MapRightUp(Vector2 p)
    {
        if (!MapRightPressed) return false;

        MapRightPressed = false;
        if (!OverMap(p)) return true;

        IssueMoveOrderWorld(ClampedMapWorld(p));
        return true;
    }

    /// <summary>
    /// The wheel adds 0.075 to the scale per notch, about the cursor.
    /// </summary>
    internal bool MapWheel(Vector2 p, float steps)
    {
        if (!OverMap(p)) return false;

        MapScaleAt(p, MapScale + 0.075f * steps);
        return true;
    }

    /// <summary>
    /// Zooms the map about <paramref name="p"/> to <paramref name="scale"/>, at least the whole-map scale.
    /// </summary>
    void MapScaleAt(Vector2 p, float scale)
    {
        if (MapScale <= 0) return;

        _mapView.ZoomAt(_mapViewport, p, Math.Max(scale, MapMinScale) / MapScale);
    }

    /// <summary>
    /// A Map tab button: centre on the camera's target, zoom in/out, or toggle a map pin visibility filter checkbox (Faithful UI).
    /// </summary>
    internal void MapAction(string widget)
    {
        if (widget == "MapCenterButton") _mapView.CentreOn(MapPoint(player.Session.Camera.Current.Target));
        else if (widget is "MapZoomInButton" or "MapZoomOutButton")
        {
            MapScaleAt(new(_mapViewport.X + _mapViewport.Width / 2, _mapViewport.Y + _mapViewport.Height / 2),
                MapScale + (widget == "MapZoomInButton" ? MapMinScale : -MapMinScale));
        }
        else if (widget == "MapFilterOwn") ShowOwnPins = !ShowOwnPins;
        else if (widget == "MapFilterOutpostTier3") ToggleOutpostTier(3);
        else if (widget == "MapFilterOutpostTier2") ToggleOutpostTier(2);
        else if (widget == "MapFilterOutpostTier1") ToggleOutpostTier(1);
        else if (widget == "MapFilterOutpostTier0") ToggleOutpostTier(0);
        else if (widget == "MapFilterCoalition") ShowCoalitionPins = !ShowCoalitionPins;
        else if (widget == "MapFilterAlly") ShowAllyPins = !ShowAllyPins;
        else if (widget == "MapFilterOther") ShowOtherPlayerPins = !ShowOtherPlayerPins;
        else if (widget == "MapFilterCustom") ShowCustomPins = !ShowCustomPins;
        else if (widget == "MapFilterPings") ShowPings = !ShowPings;
        else if (widget == "MapFilterRoads") ShowRoads = !ShowRoads;
    }

    /// <summary>
    /// Highest player outpost tier (<see cref="PlayerTownGroup"/>: 3 = Town).
    /// </summary>
    internal const int MaxOutpostTier = 3;

    /// <summary>
    /// Bitmask covering every valid player outpost tier (<c>0..MaxOutpostTier</c>).
    /// </summary>
    const int AllOutpostTiersMask = (1 << (MaxOutpostTier + 1)) - 1;

    /// <summary>
    /// Persisted map filter state loaded from and written back to <see cref="Host.UserConfig.MapFilters"/>.
    /// </summary>
    MapFilterSettings _filters = new();

    /// <summary>
    /// Ordered player outpost tiers for filter UIs (highest to lowest) paired with their <c>Kenshi_MapMarkers</c> group names.
    /// </summary>
    internal static readonly (int Tier, string Group)[] OutpostTiers =
    [
        (3, "Town"),
        (2, "Outpost"),
        (1, "Village"),
        (0, "SmallPlace"),
    ];

    /// <summary>
    /// Called whenever a persisted map filter option changes.
    /// </summary>
    internal Action<MapFilterSettings>? FiltersChanged { get; set; }

    /// <summary>
    /// Loads persisted map filter options without firing <see cref="FiltersChanged"/>.
    /// </summary>
    internal void ApplyFilters(MapFilterSettings? filters)
    {
        if (filters is null)
        {
            _filters = new();
            return;
        }

        _filters = filters.Copy();
        _filters.OutpostTierMask &= AllOutpostTiersMask;
    }

    /// <summary>
    /// Map pin visibility toggles shared by Meitou UI and Faithful UI checkboxes.
    /// </summary>
    internal bool ShowOwnPins
    {
        get => _filters.ShowOwnPins;
        set
        {
            if (_filters.ShowOwnPins == value) return;
            _filters.ShowOwnPins = value;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Bitmask of visible other factions' player outpost tiers (bits 0..3 for tiers 0..3); defaults to only tier 3 (the highest tier).
    /// The viewer's own faction's outposts always show.
    /// </summary>
    internal int OutpostTierMask
    {
        get => _filters.OutpostTierMask;
        set
        {
            int masked = value & AllOutpostTiersMask;
            if (_filters.OutpostTierMask == masked) return;
            _filters.OutpostTierMask = masked;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Whether player outpost tier <paramref name="level"/> is currently enabled by the map filter.
    /// </summary>
    internal bool ShowsOutpostTier(int level) => (OutpostTierMask & (1 << Math.Clamp(level, 0, MaxOutpostTier))) != 0;

    /// <summary>
    /// Whether the outpost tier boxes can change anything on this map: always in Clans, else only while an outpost of another faction stands
    /// (the viewer's own always show, and a placed town's twin is drawn as that town). Both map styles leave the boxes out otherwise.
    /// </summary>
    internal bool OffersOutpostTiers(WorldSnapshot snapshot)
    {
        if (IsClans(snapshot)) return true;

        for (int i = 0; i < snapshot.Outposts.Count; i++)
        {
            var outpost = snapshot.Outposts[i];
            if (!outpost.Twin && !IsViewersOutpost(snapshot, outpost)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="outpost"/> belongs to the viewer's own faction.
    /// </summary>
    static bool IsViewersOutpost(WorldSnapshot snapshot, OutpostSnapshot outpost) =>
        snapshot.Viewer.Faction >= 0 && outpost.Owner == snapshot.Viewer.Faction;

    /// <summary>
    /// Toggles visibility of player outpost tier <paramref name="level"/> on the map.
    /// </summary>
    internal void ToggleOutpostTier(int level) => OutpostTierMask ^= 1 << Math.Clamp(level, 0, MaxOutpostTier);

    /// <summary>
    /// Whether live coalition mate player pins show on the map.
    /// </summary>
    internal bool ShowCoalitionPins
    {
        get => _filters.ShowCoalitionPins;
        set
        {
            if (_filters.ShowCoalitionPins == value) return;
            _filters.ShowCoalitionPins = value;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Whether live permanent ally player pins show on the map.
    /// </summary>
    internal bool ShowAllyPins
    {
        get => _filters.ShowAllyPins;
        set
        {
            if (_filters.ShowAllyPins == value) return;
            _filters.ShowAllyPins = value;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Whether other visible human factions' player pins show on the map.
    /// </summary>
    internal bool ShowOtherPlayerPins
    {
        get => _filters.ShowOtherPlayerPins;
        set
        {
            if (_filters.ShowOtherPlayerPins == value) return;
            _filters.ShowOtherPlayerPins = value;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Whether custom user pins and pinned market outposts show on the map.
    /// </summary>
    internal bool ShowCustomPins
    {
        get => _filters.ShowCustomPins;
        set
        {
            if (_filters.ShowCustomPins == value) return;
            _filters.ShowCustomPins = value;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Whether active tactical pings show on the map.
    /// </summary>
    internal bool ShowPings
    {
        get => _filters.ShowPings;
        set
        {
            if (_filters.ShowPings == value) return;
            _filters.ShowPings = value;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Whether the world road network shows on the map (and no-build corridors when <c>--no-road-building</c> is active).
    /// </summary>
    internal bool ShowRoads
    {
        get => _filters.ShowRoads;
        set
        {
            if (_filters.ShowRoads == value) return;
            _filters.ShowRoads = value;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Whether the server's PvP zone red overlay shows on the map (on by default when a PvP zone is configured).
    /// </summary>
    internal bool ShowPvpZone
    {
        get => _filters.ShowPvpZone;
        set
        {
            if (_filters.ShowPvpZone == value) return;
            _filters.ShowPvpZone = value;
            FiltersChanged?.Invoke(_filters);
        }
    }

    /// <summary>
    /// Road polyline and no-build corridor colours used on the world map.
    /// </summary>
    internal static readonly Vector4 RoadColour = new(0.95f, 0.78f, 0.36f, 0.85f),
        RoadOutlineColour = new(0.14f, 0.1f, 0.06f, 0.55f),
        RoadMarginColour = new(0.95f, 0.25f, 0.18f, 0.2f);

    /// <summary>
    /// Translucent fill and perimeter outline colours for the PvP zone overlay on the world map.
    /// </summary>
    internal static readonly Vector4 PvpZoneFillColour = new(0.86f, 0.16f, 0.14f, 0.28f),
        PvpZoneBorderColour = new(0.96f, 0.26f, 0.22f, 0.85f);

    /// <summary>
    /// Enable pin filters and Shift-click placement on the Faithful singleplayer map.
    /// </summary>
    internal bool SingleplayerMapPins { get; set; }

    /// <summary>
    /// Once a frame: opening the map centres it on the camera and hides the movement marker; closing the overview on it marks the new discoveries
    /// seen.
    /// </summary>
    internal void UpdateMap()
    {
        bool shown = MapTabOpen;

        if (shown && !MapShown)
        {
            if (!_focusedOnOpen) _mapView.CentreOn(MapPoint(player.Session.Camera.Current.Target));
            _focusedOnOpen = false;
            _movementMarkerUntil = 0;
        }

        if (!shown && MapShown && !player.FaithfulScreens.IsOpen("overview")
            && player.Session.CurrentSnapshot.Towns.Any(t => (t & TownKnowledge.Recent) != 0))
        {
            player.Say(new SeenDiscoveriesCommand { Tick = player.Session.CommandTick });
        }

        if (!shown && MapShown)
        {
            ModMapClosed();
            player.ContextMenuWindow.CloseContextMenu();
        }

        if (!shown)
        {
            _mapViewport = default;
            MapDrag = null;
            MapRightPressed = false;
            PlacingPinCursor = false;
            if (!MapPickSticky) MapPick = null;

            _mapPickFrom = null;
            if (MapShown) _focusedChatPlace = null;
        }

        MapShown = shown;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Marker group to its image size in Kenshi_MapMarkers (<see cref="GroupSize"/>'s cache).
    /// </summary>
    readonly Dictionary<string, Vector2> _markerSizes = new(StringComparer.Ordinal);

    /// <summary>
    /// Marker group to whether Kenshi_MapMarkers has its image (<see cref="KnownGroup"/>'s cache).
    /// </summary>
    readonly Dictionary<string, bool> _knownGroups = new(StringComparer.Ordinal);

    /// <summary>
    /// The code mods' marker image files: their checks and texture lifetime (made on the first frame with code mod markers).
    /// </summary>
    ModMarkerImages? _modImages;

    /// <summary>
    /// Mod to how many of its map markers this frame has named so far (<see cref="AddModMarkers"/>).
    /// </summary>
    readonly Dictionary<string, int> _modMarkerCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// Marker kind for lazy tooltip formatting on the native Meitou map.
    /// </summary>
    internal enum NativeTooltipKind : byte
    {
        /// <summary>
        /// No tooltip.
        /// </summary>
        None,

        /// <summary>
        /// A prebuilt tooltip string (used by code mod markers).
        /// </summary>
        Literal,

        /// <summary>
        /// An explored placed town indexed into <see cref="MapTowns"/> / <see cref="WorldSnapshot.Towns"/>.
        /// </summary>
        Town,

        /// <summary>
        /// An explored camp or nest indexed into <see cref="WorldSnapshot.Camps"/>.
        /// </summary>
        Camp,

        /// <summary>
        /// A player outpost indexed into <see cref="WorldSnapshot.Outposts"/>.
        /// </summary>
        Outpost,

        /// <summary>
        /// A pinned market outpost indexed into <see cref="WorldSnapshot.MarketListings"/>.
        /// </summary>
        Market,

        /// <summary>
        /// A custom user pin indexed into <see cref="WorldSnapshot.MapPins"/>.
        /// </summary>
        UserPin,

        /// <summary>
        /// A place shared in chat indexed into <see cref="_chatPlaceHits"/>.
        /// </summary>
        ChatPlace,

        /// <summary>
        /// Another clan's character indexed into <see cref="_nativeClans"/>.
        /// </summary>
        Clan,

        /// <summary>
        /// A coalition or ally pip indexed into <see cref="WorldSnapshot.CoalitionMapPips"/>.
        /// </summary>
        AllyPip,

        /// <summary>
        /// Another human faction's visible character indexed into <see cref="_framePlayers"/>.
        /// </summary>
        Character,

        /// <summary>
        /// An active tactical ping indexed into <see cref="WorldSnapshot.ActivePings"/>.
        /// </summary>
        Ping,
    }

    /// <summary>
    /// Lightweight descriptor allowing the native map to format only the hovered marker's tooltip each frame.
    /// </summary>
    internal readonly record struct NativeTooltip(NativeTooltipKind Kind, int Index = 0, string? Text = null);

    /// <summary>
    /// One icon emitted for the native Meitou map without allocating a <see cref="UiControl"/> or property dictionary.
    /// </summary>
    internal readonly record struct NativeMapIcon(string? Group, string? Texture, UiRect Bounds, Vector4 Colour, float Angle, NativeTooltip Tooltip);

    /// <summary>
    /// One shadowed label emitted for the native Meitou map without allocating a <see cref="UiControl"/> or property dictionary.
    /// </summary>
    internal readonly record struct NativeMapLabel(string Text, float CenterX, float TopY, Vector4 Colour);

    /// <summary>
    /// Cached lookup of <see cref="WorldSnapshot.MapPlacePopulations"/> by place kind and id, rebuilt only when the snapshot's list changes.
    /// </summary>
    readonly Dictionary<(MapPlaceKind Kind, int Id), MapPlacePopulation> _placePopulations = [];

    /// <summary>
    /// The snapshot list <see cref="_placePopulations"/> was built from.
    /// </summary>
    IReadOnlyList<MapPlacePopulation>? _placePopulationsSource;

    /// <summary>
    /// Cached map from placed town site index to its twin outpost's level, rebuilt only when <see cref="WorldSnapshot.Outposts"/> changes.
    /// </summary>
    readonly Dictionary<int, int> _twinLevels = [];

    /// <summary>
    /// The snapshot list <see cref="_twinLevels"/> was built from.
    /// </summary>
    IReadOnlyList<OutpostSnapshot>? _twinLevelsSource;

    /// <summary>
    /// Reusable per-frame list of player characters in the current snapshot.
    /// </summary>
    readonly List<CharacterSnapshot> _framePlayers = [];

    /// <summary>
    /// Reusable per-frame buffer of Faithful UI map controls inserted in one bulk <see cref="List{T}.InsertRange"/> call.
    /// </summary>
    readonly List<UiControl> _pendingControls = [];

    /// <summary>
    /// Per-frame coalition/ally lookup keyed by faction index for <see cref="AddCharacterMarkers"/>.
    /// </summary>
    readonly Dictionary<int, (bool Coalition, bool Ally)> _factionStandings = [];

    /// <summary>
    /// Last frame's host/admin clan list, retained for lazy tooltip resolution on the native Meitou map.
    /// </summary>
    IReadOnlyList<HostMapClan> _nativeClans = [];

    /// <summary>
    /// Last frame's placed towns list, retained for lazy tooltip resolution on the native Meitou map.
    /// </summary>
    IReadOnlyList<TownSite> _nativeTowns = [];

    /// <summary>
    /// The placed towns (the population's sites, in the order of <see cref="WorldSnapshot.Towns"/>); the host sets it.
    /// </summary>
    public Func<IReadOnlyList<TownSite>>? MapTowns { get; set; }

    /// <summary>
    /// The road network for the optional Roads map overlay; the host sets it.
    /// </summary>
    public Func<RoadNetwork?>? MapRoads { get; set; }

    /// <summary>
    /// The active weather world (areas map and biome groups) for the PvP zone map overlay; the host sets it.
    /// </summary>
    public Func<WeatherWorld?>? MapWeather { get; set; }

    /// <summary>
    /// A faction (by string id) as the map shows it, null when unknown; the host sets it.
    /// </summary>
    public Func<string?, MapFaction?>? MapFactionOf { get; set; }

    /// <summary>
    /// A faction's string id by its index (an outpost's owner), null when unknown; the host sets it.
    /// </summary>
    public Func<int, string?>? MapFactionId { get; set; }


    /// <summary>
    /// Updates the native map viewport, prepares <see cref="ModView"/>, and returns the map image bounds and zoom level for the native Meitou Map tab.
    /// </summary>
    internal (UiRect ImageBounds, int ZoomLevel) PrepareNativeViewport(UiRect viewport)
    {
        _mapViewport = viewport;
        if (viewport.Width <= 0f || viewport.Height <= 0f)
        {
            ModView = null;
            return (viewport, 0);
        }

        float ui = UiScale;
        _mapView.MaxZoom = 1.5f * ui / MapMinScale;
        var bounds = _mapView.ImageBounds(viewport);
        int level = MapZoomLevel;
        ModView = MapTabOpen ? new(bounds, viewport, level, ui) : null;
        return (bounds, level);
    }

    /// <summary>
    /// Builds the icons and labels for the native Meitou map into caller-owned lists, avoiding per-marker dictionaries, colour string formatting,
    /// and eager tooltip construction.
    /// </summary>
    internal void BuildNativeFrame(UiRect viewport, out UiRect imageBounds, List<NativeMapIcon> icons, List<NativeMapLabel> labels)
    {
        icons.Clear();
        labels.Clear();
        var (bounds, level) = PrepareNativeViewport(viewport);
        imageBounds = bounds;
        if (viewport.Width <= 0f || viewport.Height <= 0f) return;

        var snapshot = player.Session.CurrentSnapshot;
        FillFramePlayers(snapshot);
        var frame = new MapFrame
        {
            Icons = icons,
            Labels = labels,
            Bounds = bounds,
            Ui = UiScale,
            Level = level,
            Players = _framePlayers,
        };
        PopulateFrame(ref frame, snapshot);
    }

    /// <summary>
    /// Formats the tooltip for <paramref name="icon"/> on demand (called only for the single icon under the mouse pointer).
    /// </summary>
    internal string? ResolveTooltip(in NativeMapIcon icon, WorldSnapshot snapshot)
    {
        var tip = icon.Tooltip;
        switch (tip.Kind)
        {
            case NativeTooltipKind.Literal:
                return tip.Text;
            case NativeTooltipKind.Town:
            {
                if ((uint)tip.Index >= (uint)_nativeTowns.Count || (uint)tip.Index >= (uint)snapshot.Towns.Count) return null;

                if (MarketListingForTown(snapshot, tip.Index) is { } townListing)
                    return MarketPinTooltip(townListing);

                var town = _nativeTowns[tip.Index].Town;
                var faction = MapFactionOf?.Invoke(town.Faction);
                PlacePopulationsOf(snapshot).TryGetValue((MapPlaceKind.Town, tip.Index), out var pop);
                return PlaceTooltip(town.ShownName(), faction, nest: false, pop);
            }
            case NativeTooltipKind.Camp:
            {
                if ((uint)tip.Index >= (uint)snapshot.Camps.Count) return null;

                var camp = snapshot.Camps[tip.Index];
                var faction = MapFactionOf?.Invoke(camp.FactionId);
                PlacePopulationsOf(snapshot).TryGetValue((MapPlaceKind.Camp, camp.Site), out var pop);
                return PlaceTooltip(camp.ShownName(), faction, nest: true, pop);
            }
            case NativeTooltipKind.Outpost:
            {
                if ((uint)tip.Index >= (uint)snapshot.Outposts.Count) return null;

                var outpost = snapshot.Outposts[tip.Index];
                if (MarketListingForOutpost(snapshot, outpost) is { } outpostListing)
                    return MarketPinTooltip(outpostListing);

                var faction = MapFactionOf?.Invoke(MapFactionId?.Invoke(outpost.Owner));
                PlacePopulationsOf(snapshot).TryGetValue((MapPlaceKind.Outpost, outpost.Number), out var pop);
                string name = player.ShownName("outpost", Simulation.Construction.PlayerTown.Template, outpost.Name);
                return PlaceTooltip(name, faction, nest: false, pop);
            }
            case NativeTooltipKind.Market:
                return (uint)tip.Index < (uint)snapshot.MarketListings.Count ? MarketPinTooltip(snapshot.MarketListings[tip.Index]) : null;
            case NativeTooltipKind.UserPin:
                return (uint)tip.Index < (uint)snapshot.MapPins.Count
                    ? UserPinTooltip(snapshot.MapPins[tip.Index], IsMultiplayer(snapshot))
                    : null;
            case NativeTooltipKind.ChatPlace:
                if ((uint)tip.Index >= (uint)_chatPlaceHits.Count) return null;
                var chat = _chatPlaceHits[tip.Index];
                return ChatPlaceTooltip(chat.Name, chat.Place);
            case NativeTooltipKind.Clan:
            {
                if ((uint)tip.Index >= (uint)_nativeClans.Count) return null;

                var clan = _nativeClans[tip.Index];
                var faction = MapFactionOf?.Invoke(MapFactionId?.Invoke(clan.FactionIndex));
                return PlaceTooltip(clan.Players, faction, clan.Faction);
            }
            case NativeTooltipKind.AllyPip:
            {
                if ((uint)tip.Index >= (uint)snapshot.CoalitionMapPips.Count) return null;

                var pip = snapshot.CoalitionMapPips[tip.Index];
                string facName = player.ShownFactionName(pip.Faction) ?? "";
                string role = pip.CoalitionMate ? Loc.Tr("Coalition") : Loc.Tr("Ally");
                string status = pip.Downed ? " [" + Loc.Tr("Downed") + "]" : "";
                return pip.Name + status + "\n" + facName + " (" + role + ")";
            }
            case NativeTooltipKind.Character:
                if ((uint)tip.Index >= (uint)_framePlayers.Count) return null;
                var ch = _framePlayers[tip.Index];
                return ch.Name + "\n" + (player.ShownFactionName(ch.Faction) ?? "");
            case NativeTooltipKind.Ping:
                if ((uint)tip.Index >= (uint)snapshot.ActivePings.Count) return null;
                var ping = snapshot.ActivePings[tip.Index];
                return PingKindLabel(ping.Kind) + "\n" + Loc.Tr("By:") + "\t" + ping.SenderName;
            default:
                return null;
        }
    }

    /// <summary>
    /// Refills <see cref="_framePlayers"/> with the player characters from <paramref name="snapshot"/> without allocating.
    /// </summary>
    void FillFramePlayers(WorldSnapshot snapshot)
    {
        _framePlayers.Clear();
        var chars = snapshot.Characters;
        for (int i = 0; i < chars.Count; i++)
        {
            if (chars[i].IsPlayer) _framePlayers.Add(chars[i]);
        }
    }

    /// <summary>
    /// Runs the shared marker pipeline (places, mod markers, custom pins, chat places, squads, players, pings, movement, camera) for
    /// <paramref name="frame"/>.
    /// </summary>
    void PopulateFrame(ref MapFrame frame, WorldSnapshot snapshot)
    {
        AddPlaces(ref frame, snapshot);
        if (frame.Icons is null && TryGetHubMapBadge(frame.Bounds, snapshot, out var hubBadge, out var hubView) && hubView is not null)
        {
            string hubTip = TooltipRuntime.TitleTag + Loc.Tr("Hub contributions")
                + "\n" + TooltipRuntime.MainTag + Loc.Tr("Tier {1}", hubView.Tier) + " (" + hubView.Tier + "/5)"
                + "\n" + TooltipRuntime.MainTag + Loc.Tr("Contributing clans {1}", hubView.Contributors);
            AddMarker(ref frame, "map-hub-project", "Town", hubBadge, new Vector4(0.95f, 0.78f, 0.35f, 1f), tooltip: hubTip);
        }
        AddModMarkers(ref frame, snapshot);
        if (ShowCustomPins)
        {
            AddMarketPins(ref frame, snapshot);
            AddUserPins(ref frame, snapshot);
        }

        AddChatPlaces(ref frame);
        if (frame.Level > 0) AddSquadMarkers(ref frame, snapshot.MapSquads);

        // Player pins (own, coalition, allies, other visible players) remain visible even when zoomed out (level == 0).
        if (ShowOtherPlayerPins) AddOtherClanMarkers(ref frame);
        AddCoalitionAndAllyPips(ref frame, snapshot);
        AddCharacterMarkers(ref frame);
        if (ShowPings) AddTacticalPingMarkers(ref frame, snapshot);

        if (Stopwatch.GetTimestamp() < _movementMarkerUntil)
        {
            var size = GroupSize("Movement") * frame.Ui;
            var at = MapScreen(ref frame, _movementMarker);
            AddMarker(ref frame, "map-movement", "Movement", new(at.X - size.X / 2, at.Y - size.Y, size.X, size.Y), MovementColour);
        }

        AddCameraMarker(ref frame);
    }

    /// <summary>
    /// Pans the map by <paramref name="delta"/> pixels.
    /// </summary>
    internal void PanBy(Vector2 delta) => _mapView.Pan(_mapViewport, delta);

    /// <summary>
    /// Converts screen point <paramref name="p"/> to a world position clamped inside the map bounds.
    /// </summary>
    Vector3 ClampedMapWorld(Vector2 p) => MapWorld(Vector2.Clamp(_mapView.At(_mapViewport, p), Vector2.Zero, Vector2.One));

    /// <summary>
    /// Issues a map right-click move order at screen point <paramref name="p"/> (same logic as <see cref="MapRightUp"/>).
    /// </summary>
    internal void IssueMoveOrderAt(Vector2 p)
    {
        if (!_mapViewport.Contains(p.X, p.Y)) return;

        IssueMoveOrderWorld(ClampedMapWorld(p));
    }

    /// <summary>
    /// Issues a map move order for the selected characters to world position <paramref name="at"/> and shows the movement marker.
    /// </summary>
    void IssueMoveOrderWorld(Vector3 at)
    {
        if (player.SelectedIds().Count == 0) return;

        at.Y = MathF.Max(player.Ground(at.X, at.Z), 100);
        player.Move(at, queued: false);
        _movementMarker = at;
        _movementMarkerUntil = Stopwatch.GetTimestamp() + (long)(MovementMarkerSeconds * Stopwatch.Frequency);
    }

    /// <summary>
    /// Teleports the selected characters to map world position <paramref name="at"/> (server admins only) and centres the camera there.
    /// </summary>
    void TeleportSelectedTo(Vector3 at)
    {
        if (!player.IsServerAdmin || player.SelectedIds().Count == 0) return;

        player.Say(new DebugTeleport([], at) { Tick = player.Session.CommandTick });
        var view = player.Session.Camera.Current;
        player.Session.Camera.Place(new Vector2(at.X, at.Z), view.Yaw, view.Pitch, view.Distance);
    }

    /// <summary>
    /// Converts a screen position inside the map viewport to world XZ coordinates; returns null when outside the map viewport.
    /// </summary>
    internal Vector3? WorldAt(Vector2 screenPoint)
    {
        if (!_mapViewport.Contains(screenPoint.X, screenPoint.Y)) return null;

        var norm = _mapView.At(_mapViewport, screenPoint);
        if (norm.X < 0f || norm.X > 1f || norm.Y < 0f || norm.Y > 1f) return null;

        return MapWorld(norm);
    }

    /// <summary>
    /// Centers the map view on world coordinates <paramref name="world"/>.
    /// </summary>
    internal void CenterOnWorld(Vector3 world) => _mapView.CentreOn(MapPoint(world));

    /// <summary>
    /// Triggers the debug map pick callback at screen point <paramref name="p"/> when armed.
    /// </summary>
    internal bool TryPickAt(Vector2 p)
    {
        if (MapPick is not { } pick || !_mapViewport.Contains(p.X, p.Y)) return false;
        if (!MapPickSticky) MapPick = null;

        pick(MapWorld(Vector2.Clamp(_mapView.At(_mapViewport, p), Vector2.Zero, Vector2.One)));
        return true;
    }

    /// <summary>
    /// MarkerAlly, MarkerNeutral, MarkerEnemy, MarkerPlayer and MarkerMovement of data/gui/colours/kenshi_colours.xml; PlayerSelected is the game's
    /// built-in one (not in the file); MemberColour, another player's characters of the viewer's faction in multiplayer, is Meitou's.
    /// </summary>
    internal static readonly Vector4 AllyColour = Rgb(0x5cb473), NeutralColour = Rgb(0xdfdfdf), EnemyColour = Rgb(0xe65139), PlayerColour = Rgb(0x8dcdff),
        MovementColour = Rgb(0x79b44b), SelectedColour = new(0.652f, 0.903f, 1, 1), MemberColour = Rgb(0xf2cc3d), CoalitionColour = Rgb(0xd4a65a);

    /// <summary>
    /// A <c>0xrrggbb</c> colour as an opaque RGBA vector.
    /// </summary>
    static Vector4 Rgb(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);

    /// <summary>
    /// One frame's map drawing: the control list, the index of the last control inserted after the map image, the image's bounds, the UI scale,
    /// the zoom level and the player's characters.
    /// </summary>
    ref struct MapFrame
    {
        /// <summary>
        /// Buffered Faithful UI controls to bulk-insert after the map image; null when building for the native Meitou map.
        /// </summary>
        public List<UiControl>? Controls;

        /// <summary>
        /// Output icon list for the native Meitou map; null when building Faithful UI controls.
        /// </summary>
        public List<NativeMapIcon>? Icons;

        /// <summary>
        /// Output label list for the native Meitou map; null when building Faithful UI controls.
        /// </summary>
        public List<NativeMapLabel>? Labels;

        /// <summary>
        /// The map image's bounds on screen.
        /// </summary>
        public UiRect Bounds;

        /// <summary>
        /// The UI scale (<see cref="UiScale"/>).
        /// </summary>
        public float Ui;

        /// <summary>
        /// The zoom level (<see cref="MapZoomLevel"/>).
        /// </summary>
        public int Level;

        /// <summary>
        /// The player's characters.
        /// </summary>
        public List<CharacterSnapshot> Players;
    }

    /// <summary>
    /// Fits the map image into the overview's MapImage slot and adds the places, the player's characters, the movement marker and the camera over it.
    /// </summary>
    internal void AddMapContent(string id, List<UiControl> controls)
    {
        if (id != "overview") return;

        int imageIndex = controls.FindIndex(c => c.Name == "MapImage");

        ModView = null;
        if (imageIndex < 0)
        {
            _mapViewport = default;
            return;
        }

        var image = controls[imageIndex];
        _mapViewport = image.Bounds.Intersect(image.Clip ?? image.Bounds);
        if (_mapViewport.Width <= 0 || _mapViewport.Height <= 0) return;

        float ui = UiScale;
        _mapView.MaxZoom = 1.5f * ui / MapMinScale;
        var bounds = _mapView.ImageBounds(_mapViewport);
        controls[imageIndex] = image with { Bounds = bounds, Clip = _mapViewport, Pickable = true };
        int level = MapZoomLevel;
        if (MapTabOpen) ModView = new(bounds, _mapViewport, level, ui);

        // Towns, camps and nests: discovered ones only; which zoom levels show each kind, its size, label and tooltip (docs/game/ui-screens.md
        // "Map").
        var snapshot = player.Session.CurrentSnapshot;
        FillFramePlayers(snapshot);
        _pendingControls.Clear();
        var frame = new MapFrame { Controls = _pendingControls, Bounds = bounds, Ui = ui, Level = level, Players = _framePlayers };
        if (ShowRoads || player.HasModMapLines) AddFaithfulLines(ref frame);
        PopulateFrame(ref frame, snapshot);

        if (_pendingControls.Count > 0) controls.InsertRange(imageIndex + 1, _pendingControls);
        AddFaithfulFilterCheckboxes(controls, snapshot, ui);
    }

    /// <summary>
    /// A world point's place on the map image.
    /// </summary>
    static Vector2 MapScreen(ref MapFrame frame, Vector3 world)
    {
        var n = MapPoint(world);
        return new(frame.Bounds.X + n.X * frame.Bounds.Width, frame.Bounds.Y + n.Y * frame.Bounds.Height);
    }

    /// <summary>
    /// A marker group's image size in Kenshi_MapMarkers (32 when unknown), cached.
    /// </summary>
    Vector2 GroupSize(string group)
    {
        if (_markerSizes.TryGetValue(group, out var known)) return known;

        var props = new Dictionary<string, string> { ["ImageResource"] = "Kenshi_MapMarkers", ["ImageGroup"] = group, ["ImageName"] = group };
        return _markerSizes[group] = MyGuiImages.Resolve(player.UiResources, props) is { } i ? new(i.Source.Width, i.Source.Height) : new(32);
    }

    /// <summary>
    /// Whether Kenshi_MapMarkers has an image for <paramref name="group"/>, cached (a code mod's marker must name one).
    /// </summary>
    bool KnownGroup(string group)
    {
        if (_knownGroups.TryGetValue(group, out bool known)) return known;

        var props = new Dictionary<string, string> { ["ImageResource"] = "Kenshi_MapMarkers", ["ImageGroup"] = group, ["ImageName"] = group };
        return _knownGroups[group] = MyGuiImages.Resolve(player.UiResources, props) is not null;
    }

    /// <summary>
    /// A map marker of <paramref name="group"/> (or the image file <paramref name="image"/>, a code mod's), tinted and turned, with a place's
    /// tooltip; skipped when it lies outside the viewport.
    /// </summary>
    void AddMarker(ref MapFrame frame, string name, string group, UiRect box, Vector4 colour, float angle = 0, string? tooltip = null,
        string? image = null, NativeTooltip nativeTooltip = default)
    {
        if (box.Intersect(_mapViewport).Width <= 0 || box.Intersect(_mapViewport).Height <= 0) return;

        if (frame.Icons is { } icons)
        {
            var tip = nativeTooltip.Kind != NativeTooltipKind.None
                ? nativeTooltip
                : tooltip is not null
                    ? new NativeTooltip(NativeTooltipKind.Literal, Text: tooltip)
                    : default;
            icons.Add(new(image is null ? group : null, image is null ? null : Rendering.Ui.UiPainter.IconTexture(image), box, colour, angle, tip));
            return;
        }

        var props = image is null
            ? new Dictionary<string, string> { ["ImageResource"] = "Kenshi_MapMarkers", ["ImageGroup"] = group, ["ImageName"] = group }
            : new Dictionary<string, string> { ["ImageTexture"] = Rendering.Ui.UiPainter.IconTexture(image) };
        props["Colour"] = FormattableString.Invariant($"{colour.X} {colour.Y} {colour.Z} {colour.W}");
        if (angle != 0) props["ImageAngle"] = angle.ToString(CultureInfo.InvariantCulture);

        // Type 4, a map place (the original's "hand" payload, FUN_140922e60): rows of the data, a tab between a row's label and value.
        if (tooltip is not null)
        {
            props[UiTooltips.Type] = "4";
            props[UiTooltips.Data] = tooltip;
        }

        frame.Controls!.Add(new(name, "ImageBox", box, "", "", "", true, props, default, Pickable: tooltip is not null, Clip: _mapViewport));
    }

    /// <summary>
    /// A place's name under its marker, centred on <paramref name="topCentre"/>, over its shadow.
    /// </summary>
    void AddLabel(ref MapFrame frame, string name, string text, Vector2 topCentre, Vector4 colour)
    {
        if (frame.Labels is { } labels)
        {
            labels.Add(new(text, topCentre.X, topCentre.Y, colour));
            return;
        }

        float width = 400 * frame.Ui, height = 24 * frame.Ui;
        var props = new Dictionary<string, string> { ["FontName"] = "Kenshi_StandardFont_Medium", ["TextAlign"] = "HCenter Top" };

        // MyGUI's text shadow: the text again in black, a pixel down and right, under it.
        frame.Controls!.Add(new(name + "-shadow", "TextBox", new(topCentre.X - width / 2 + 1, topCentre.Y + 1, width, height), text, "",
            "", true, props, default, new Vector4(0, 0, 0, colour.W), Pickable: false, TextScale: frame.Ui, Clip: _mapViewport));
        frame.Controls.Add(new(name, "TextBox", new(topCentre.X - width / 2, topCentre.Y, width, height), text, "", "", true, props,
            default, colour, Pickable: false, TextScale: frame.Ui, Clip: _mapViewport));
    }

    /// <summary>
    /// The discovered towns, the known camps and nests, the viewer's own faction's outposts (always shown), and other factions' outposts filtered by
    /// <see cref="OutpostTierMask"/>.
    /// </summary>
    void AddPlaces(ref MapFrame frame, WorldSnapshot snapshot)
    {
        var populations = PlacePopulationsOf(snapshot);
        var twins = TwinLevelsOf(snapshot);
        bool lazy = frame.Icons is not null;
        if (MapTowns?.Invoke() is { } towns)
        {
            _nativeTowns = towns;
            for (int i = 0; i < towns.Count && i < snapshot.Towns.Count; i++)
            {
                if ((snapshot.Towns[i] & TownKnowledge.Discovered) != 0 && towns[i].Town.Type is not (TownType.NestMarker or TownType.Null))
                {
                    var town = towns[i].Town;
                    MapPlacePopulation? pop = null;
                    if (!lazy) populations.TryGetValue((MapPlaceKind.Town, i), out pop);
                    int? twinLevel = twins.TryGetValue(i, out int lv) ? lv : null;
                    AddPlace(ref frame, "map-town-" + i, town.Type, town.ShownName(), town.ShownName(unexplored: true), town.Faction,
                        towns[i].Position, snapshot.Towns[i], twinLevel, pop, new(NativeTooltipKind.Town, i),
                        playerOutpost: twinLevel.HasValue,
                        marketListing: !lazy && twinLevel.HasValue ? MarketListingForTown(snapshot, i) : null);
                }
            }
        }
        else
        {
            _nativeTowns = [];
        }

        for (int i = 0; i < snapshot.Camps.Count; i++)
        {
            var camp = snapshot.Camps[i];
            if ((camp.Known & TownKnowledge.Discovered) != 0 && camp.Position is { } at)
            {
                MapPlacePopulation? pop = null;
                if (!lazy) populations.TryGetValue((MapPlaceKind.Camp, camp.Site), out pop);
                AddPlace(ref frame, "map-camp-" + camp.Site, TownType.Nest, camp.ShownName(), "", camp.FactionId, at, camp.Known, level: null, pop,
                    new(NativeTooltipKind.Camp, i));
            }
        }

        // The player's outposts: TOWN player_town_template (type 1), in the same town list, made discovered and explored (FUN_140934e10). A placed
        // town's twin is that town, drawn above with its own marker. The viewer's own faction's outposts always show regardless of tier filters.
        for (int i = 0; i < snapshot.Outposts.Count; i++)
        {
            var outpost = snapshot.Outposts[i];
            if (outpost.Twin) continue;

            if (!IsViewersOutpost(snapshot, outpost) && !ShowsOutpostTier(outpost.Level)) continue;

            MapPlacePopulation? pop = null;
            if (!lazy) populations.TryGetValue((MapPlaceKind.Outpost, outpost.Number), out pop);
            AddPlace(ref frame, "map-outpost-" + outpost.Number, TownType.Outpost,
                player.ShownName("outpost", Simulation.Construction.PlayerTown.Template, outpost.Name), "", MapFactionId?.Invoke(outpost.Owner),
                outpost.Position, TownKnowledge.Discovered | TownKnowledge.Explored, outpost.Level, pop,
                new(NativeTooltipKind.Outpost, i), alwaysShow: true, playerOutpost: true,
                marketListing: !lazy ? MarketListingForOutpost(snapshot, outpost) : null);
        }
    }

    /// <summary>
    /// Indexed lookup of placed-town twin levels, refreshed only when <see cref="WorldSnapshot.Outposts"/> publishes a new list.
    /// </summary>
    Dictionary<int, int> TwinLevelsOf(WorldSnapshot snapshot)
    {
        var outposts = snapshot.Outposts;
        if (ReferenceEquals(outposts, _twinLevelsSource)) return _twinLevels;

        _twinLevelsSource = outposts;
        _twinLevels.Clear();
        for (int i = 0; i < outposts.Count; i++)
        {
            var o = outposts[i];
            if (o.Twin) _twinLevels[o.Site] = o.Level;
        }

        return _twinLevels;
    }

    /// <summary>
    /// Indexed lookup of <see cref="WorldSnapshot.MapPlacePopulations"/>, refreshed only when the snapshot publishes a new list.
    /// </summary>
    Dictionary<(MapPlaceKind Kind, int Id), MapPlacePopulation> PlacePopulationsOf(WorldSnapshot snapshot)
    {
        var list = snapshot.MapPlacePopulations;
        if (ReferenceEquals(list, _placePopulationsSource)) return _placePopulations;

        _placePopulationsSource = list;
        _placePopulations.Clear();
        for (int i = 0; i < list.Count; i++) _placePopulations[(list[i].Kind, list[i].Id)] = list[i];
        return _placePopulations;
    }

    /// <summary>
    /// The marker group of a town whose faction is the player's, by its level (Town slot 111 <c>FUN_14048d970</c> with its jump table, read from the
    /// exe): 1 Village, 2 Outpost, 3 Town, any other SmallPlace.
    /// </summary>
    static string PlayerTownGroup(int level) => level switch
    {
        1 => "Village",
        2 => "Outpost",
        3 => "Town",
        _ => "SmallPlace",
    };

    /// <summary>
    /// The marker group of a town of type <paramref name="type"/> (Town slot 111, a nest's <c>FUN_14048d900</c>).
    /// </summary>
    static string TownGroup(TownType type, MapFaction? faction) => type switch
    {
        TownType.Nest => faction?.Wildlife == true ? "Nest" : "Camp",
        TownType.Outpost or TownType.Military or TownType.Prison => "Outpost",
        TownType.Town => "Town",
        TownType.Village => "Village",
        TownType.Ruins => "Ruin",
        TownType.SlaveCamp => "Workcamp",
        _ => "SmallPlace",
    };

    /// <summary>
    /// Whether a player character stands within <see cref="NestShowRange"/> of <paramref name="at"/> (a nest shows only then).
    /// </summary>
    static bool PlayerNear(List<CharacterSnapshot> players, Vector3 at) =>
        players.Any(c => Vector2.DistanceSquared(new(c.Position.X, c.Position.Z), new(at.X, at.Z)) <= NestShowRange * NestShowRange);

    /// <summary>
    /// One place: its marker when the zoom level shows its kind, sized and coloured by the faction's standing, a New Discovered mark and its label.
    /// Any non-nest of the viewer's faction shows at every zoom level (<c>FUN_14048bcb0</c>), and any human outpost or twin (<paramref name="level"/>
    /// not null, or a non-nest of the viewer's faction without one) takes its level's group (<see cref="PlayerTownGroup"/>), sized by its type all
    /// the same (<c>FUN_14048fd10</c>).
    /// </summary>
    void AddPlace(ref MapFrame frame, string name, TownType type, string townName, string unexploredName, string? factionId, Vector3 position,
        TownKnowledge known, int? level, MapPlacePopulation? population, NativeTooltip nativeTooltip = default, bool alwaysShow = false,
        bool playerOutpost = false, MarketOutpostListing? marketListing = null)
    {
        bool nest = type == TownType.Nest, recent = (known & TownKnowledge.Recent) != 0, explored = (known & TownKnowledge.Explored) != 0;
        if (nest && !PlayerNear(frame.Players, position)) return;

        var faction = MapFactionOf?.Invoke(factionId);
        bool players = !nest && faction?.Standing == MapStanding.Player;
        int least = alwaysShow ? 0 : nest ? 2 : players || recent || type == TownType.Town ? 0 : type == TownType.PointOfInterest ? 2 : 1;
        if (frame.Level < least) return;

        string group = level is { } lv
            ? PlayerTownGroup(lv)
            : players
                ? PlayerTownGroup(0)
                : TownGroup(type, faction);
        float factor = frame.Level == 0 ? 0.5f : type == TownType.Town ? (frame.Level == 1 ? 0.75f : 1) : 0.85f;
        var size = GroupSize(group) * frame.Ui * factor;
        var centre = MapScreen(ref frame, position);
        var box = new UiRect(centre.X - size.X / 2, centre.Y - size.Y / 2, size.X, size.Y);
        var colour = playerOutpost ? PlayerColour
            : explored ? StandingColour(faction?.Standing)
            : NeutralColour;
        string shownName = explored || unexploredName.Length == 0 ? townName : unexploredName;
        if (!Shown(UiMapMarkerKind.Place, name, position, group, ref colour)) return;

        // An explored place's tooltip: market orders for player towns that have them, else name, faction, relations, population and residents.
        bool lazy = frame.Icons is not null;
        string? tooltip = explored && !lazy
            ? marketListing is not null ? MarketPinTooltip(marketListing) : PlaceTooltip(shownName, faction, nest, population)
            : null;
        AddMarker(ref frame, name, group, box, colour, tooltip: tooltip, nativeTooltip: explored && lazy ? nativeTooltip : default);

        if (recent)
        {
            var mark = GroupSize("NewDiscovered") * frame.Ui * 0.5f;
            AddMarker(ref frame, name + "-new", "NewDiscovered", new(box.X + box.Width - mark.X / 2, box.Y - mark.Y / 2, mark.X, mark.Y), Vector4.One);
        }

        if (frame.Level > 0 && !nest)
            AddLabel(ref frame, name + "-label", shownName, new(centre.X, box.Y + box.Height + MathF.Round(3.2f * frame.Ui)), colour);
    }

    /// <summary>
    /// A clan marker's tooltip rows: its name, Faction and Relations ("-" when unknown); <paramref name="factionName"/> names the faction in place
    /// of its record's.
    /// </summary>
    static string PlaceTooltip(string shownName, MapFaction? faction, string? factionName = null)
    {
        string relation = faction is { } f ? MathF.Round(f.Relation).ToString(CultureInfo.InvariantCulture) : "-";
        return $"{shownName}\nFaction:\t{factionName ?? faction?.Name ?? "-"}\nRelations:\t{relation}";
    }

    /// <summary>
    /// An explored town's, camp's or outpost's tooltip rows (<c>FUN_140922e60</c>, <c>FUN_1408f9c50</c>): name, Faction, Relations, the five
    /// population rows (with <c>???</c> before <c>started</c> and <c>DEAD</c> in Bad red on <c>ded</c>), and for non-nests Residents and any
    /// Hostile Occupiers.
    /// </summary>
    string PlaceTooltip(string shownName, MapFaction? faction, bool nest, MapPlacePopulation? population)
    {
        var sb = new StringBuilder(160);
        string relation = faction is { } f ? MathF.Round(f.Relation).ToString(CultureInfo.InvariantCulture) : "-";
        sb.Append("#492620").Append(shownName);
        AppendRow(sb, "Faction:", faction?.Name ?? "-", "#492620");
        AppendRow(sb, "Relations:", relation);

        AppendPopulationRows(sb, population);
        if (!nest) AppendTownDetailRows(sb, population);
        return sb.ToString();
    }

    /// <summary>
    /// Appends one tab-separated tooltip row to <paramref name="sb"/>, with an optional leading colour tag on the label.
    /// </summary>
    static void AppendRow(StringBuilder sb, string label, string value, string tag = "") =>
        sb.Append('\n').Append(tag).Append(label).Append('\t').Append(value);

    /// <summary>
    /// Appends the five <c>TownPopulationManager</c> tooltip rows (<c>FUN_1408f9c50</c>) to <paramref name="sb"/>.
    /// </summary>
    static void AppendPopulationRows(StringBuilder sb, MapPlacePopulation? population)
    {
        bool started = population?.Started == true;
        bool dead = population?.Dead == true;
        string deadText = dead ? "#59231a" + Loc.Tr("Dead").ToUpperInvariant() : "";

        string residentsMax = dead ? deadText
            : !started ? "???/???"
            : Loc.Format("{1,num}/{2,num}", population!.ResidentsCurrent, population.ResidentsDesired);
        string actualResidents = dead ? deadText
            : !started ? "???"
            : Loc.Format("{1,num}", population!.ActualResidents);
        string roamingMax = dead ? deadText
            : Loc.Format("{1,num}/{2,num}", population?.RoamingCurrent ?? 0, population?.RoamingDesired ?? 0);
        string roamingPop = Loc.Format("{1,num}", population?.RoamingPopulation ?? 0);
        string roamingSquads = Loc.Format("{1,num}", population?.RoamingSquads ?? 0);

        AppendRow(sb, "Residents max:", residentsMax);
        AppendRow(sb, "Actual Num Residents:", actualResidents);
        AppendRow(sb, "Roaming currentMax/desiredMax:", roamingMax);
        AppendRow(sb, "Roaming Population:", roamingPop);
        AppendRow(sb, "Num Roaming Squads:", roamingSquads);
    }

    /// <summary>
    /// Appends a town's <c>Residents:</c> faction list and, when non-empty, its <c>Hostile Occupiers:</c> list (<c>FUN_140922e60</c>).
    /// </summary>
    void AppendTownDetailRows(StringBuilder sb, MapPlacePopulation? population)
    {
        sb.Append('\n').Append("#492620").Append("Residents:");
        if (population is null) return;

        foreach (int faction in population.ResidentFactions)
        {
            if (player.ShownFactionName(faction) is { Length: > 0 } name) sb.Append("\n-").Append(name);
        }

        if (population.HostileOccupiers.Count == 0) return;

        sb.Append('\n').Append("#59231a").Append("Hostile Occupiers:");
        foreach (string occupier in population.HostileOccupiers)
            sb.Append("\n-").Append(string.IsNullOrEmpty(occupier) ? "???" : occupier);
    }

    /// <summary>
    /// A map marker's colour for the player's standing to its faction (neutral when unknown).
    /// </summary>
    static Vector4 StandingColour(MapStanding? standing) => standing switch
    {
        MapStanding.Player => PlayerColour,
        MapStanding.Ally => AllyColour,
        MapStanding.Enemy => EnemyColour,
        _ => NeutralColour,
    };

    /// <summary>
    /// The code mods' markers (<see cref="UiRegistration.AddMapMarkers"/>), from the zoom level each asks, centred on its point, sized by its group's
    /// image (32 pixels square for an image file without a group) and the zoom as a place's is, drawn from its image file when it names one, with
    /// its label from zoom level 1. A marker's control is named by its mod and its place in that mod's list.
    /// </summary>
    void AddModMarkers(ref MapFrame frame, WorldSnapshot snapshot)
    {
        if (!player.HasModMapMarkers) return;

        _modImages ??= new(player);
        var markers = player.ModMapMarkers(new UiMapContext(snapshot, frame.Level), KnownGroup, _modImages.Problem);
        _modImages.EndFrame();

        // Counted per mod, not per run of a mod's markers: a mod's sources need not sit together in registration order.
        _modMarkerCounts.Clear();
        for (int i = 0; i < markers.Count; i++)
        {
            var (owner, m) = markers[i];
            _modMarkerCounts.TryGetValue(owner, out int k);
            _modMarkerCounts[owner] = k + 1;
            if (frame.Level < m.FromLevel) continue;

            string name = $"map-mod-{owner}-{k}";
            var picture = string.IsNullOrEmpty(m.Group) ? new Vector2(32) : GroupSize(m.Group);
            var size = picture * frame.Ui * (frame.Level == 0 ? 0.5f : 0.85f) * m.Scale;
            var centre = MapScreen(ref frame, new(m.At.X, 0, m.At.Y));
            var box = new UiRect(centre.X - size.X / 2, centre.Y - size.Y / 2, size.X, size.Y);
            AddMarker(ref frame, name, m.Group, box, m.Colour, tooltip: m.Tooltip, image: m.Image);
            if (frame.Level > 0 && !string.IsNullOrEmpty(m.Label))
                AddLabel(ref frame, name + "-label", m.Label, new(centre.X, box.Y + box.Height + MathF.Round(3.2f * frame.Ui)), m.Colour);
        }
    }

    /// <summary>
    /// The code mods' lines (<see cref="UiRegistration.AddMapLines"/>) that show at the map's zoom level, for either style to draw over the roads.
    /// </summary>
    internal IEnumerable<UiMapLine> ModLines()
    {
        if (!player.HasModMapLines) return [];

        int level = MapZoomLevel;
        return player.ModMapLines(new UiMapContext(player.Session.CurrentSnapshot, level)).Where(line => level >= line.FromLevel);
    }

    /// <summary>
    /// The player characters the snapshot holds: the viewer's faction's (<see cref="CharacterColour"/>), and another human faction's (in
    /// multiplayer, those near the viewer) in the viewer's standing to it. Shown at all zoom levels (scaled down slightly when zoomed out).
    /// </summary>
    void AddCharacterMarkers(ref MapFrame frame)
    {
        float zoomScale = frame.Level == 0 ? 0.78f : 1f;
        var size = GroupSize("Character") * frame.Ui * zoomScale;
        var others = OthersCharacters();
        var snap = player.Session.CurrentSnapshot;
        bool lazy = frame.Icons is not null;
        _factionStandings.Clear();

        for (int i = 0; i < frame.Players.Count; i++)
        {
            var character = frame.Players[i];
            bool viewers = player.IsViewers(character);
            if (viewers && !ShowOwnPins) continue;

            bool isCoal = false;
            if (!viewers)
            {
                bool isAlly;
                if (!_factionStandings.TryGetValue(character.Faction, out var standing))
                {
                    isCoal = DiplomacySection.IsCoalitionMate(snap, snap.Viewer.Faction, character.Faction);
                    isAlly = !isCoal && snap.Treaties.Count > 0 && snap.Treaties.Any(t =>
                        ((t.First == snap.Viewer.Faction && t.Second == character.Faction)
                            || (t.First == character.Faction && t.Second == snap.Viewer.Faction))
                        && t.Treaty == Data.Gameplay.FactionTreaty.Allied);
                    standing = (isCoal, isAlly);
                    _factionStandings[character.Faction] = standing;
                }
                else
                {
                    (isCoal, isAlly) = standing;
                }

                if (isCoal && !ShowCoalitionPins) continue;
                if (isAlly && !ShowAllyPins) continue;
                if (!isCoal && !isAlly && !ShowOtherPlayerPins) continue;
            }

            string name = "map-character-" + character.Id;
            var where = player.Where(character);
            var colour = viewers ? CharacterColour(character, others)
                : isCoal ? CoalitionColour
                : OtherFactionColour(character.Faction);
            if (!Shown(UiMapMarkerKind.Character, name, where, "Character", ref colour, character.Id, character.Selected)) continue;

            var at = MapScreen(ref frame, where);
            string? tip = viewers || lazy ? null : (character.Name + "\n" + (player.ShownFactionName(character.Faction) ?? ""));
            var nativeTip = !viewers && lazy ? new NativeTooltip(NativeTooltipKind.Character, i) : default;
            AddMarker(ref frame, name, "Character", new(at.X - size.X / 2, at.Y - size.Y / 2, size.X, size.Y), colour, tooltip: tip,
                nativeTooltip: nativeTip);
        }
    }

    /// <summary>
    /// Live world map pins for coalition mates and permanent allies (<see cref="WorldSnapshot.CoalitionMapPips"/>), visible at all zoom levels
    /// unless disabled by <see cref="ShowCoalitionPins"/> / <see cref="ShowAllyPins"/>.
    /// </summary>
    void AddCoalitionAndAllyPips(ref MapFrame frame, WorldSnapshot snapshot)
    {
        var pips = snapshot.CoalitionMapPips;
        if (pips.Count == 0) return;

        float zoomScale = frame.Level == 0 ? 0.78f : 1f;
        var size = GroupSize("Character") * frame.Ui * zoomScale;
        bool lazy = frame.Icons is not null;
        HashSet<CharacterId>? localIds = null;
        for (int i = 0; i < frame.Players.Count; i++) (localIds ??= []).Add(frame.Players[i].Id);

        for (int i = 0; i < pips.Count; i++)
        {
            var pip = pips[i];
            if (pip.CoalitionMate && !ShowCoalitionPins) continue;
            if (!pip.CoalitionMate && !ShowAllyPins) continue;
            if (localIds is not null && localIds.Contains(pip.Character)) continue;

            string? tip = null;
            if (!lazy)
            {
                string facName = player.ShownFactionName(pip.Faction) ?? "";
                string role = pip.CoalitionMate ? Loc.Tr("Coalition") : Loc.Tr("Ally");
                string status = pip.Downed ? " [" + Loc.Tr("Downed") + "]" : "";
                tip = pip.Name + status + "\n" + facName + " (" + role + ")";
            }

            var colour = pip.Downed ? EnemyColour : pip.CoalitionMate ? CoalitionColour : AllyColour;
            var point = new Vector3(pip.X, 0f, pip.Z);
            string name = "map-ally-" + pip.Faction + "-" + i;
            if (!Shown(UiMapMarkerKind.OtherClan, name, point, "Character", ref colour)) continue;

            var at = MapScreen(ref frame, point);
            AddMarker(ref frame, name, "Character", new(at.X - size.X / 2, at.Y - size.Y / 2, size.X, size.Y), colour, tooltip: tip,
                nativeTooltip: lazy ? new(NativeTooltipKind.AllyPip, i) : default);
        }
    }

    /// <summary>
    /// Renders active tactical pings (<see cref="WorldSnapshot.ActivePings"/>) on the world map.
    /// </summary>
    void AddTacticalPingMarkers(ref MapFrame frame, WorldSnapshot snapshot)
    {
        var pings = snapshot.ActivePings;
        if (pings.Count == 0) return;

        var size = GroupSize("SmallPlace") * frame.Ui * 0.9f;
        bool lazy = frame.Icons is not null;
        for (int i = 0; i < pings.Count; i++)
        {
            var ping = pings[i];
            if (ping.ExpiresTick <= snapshot.Tick) continue;

            var colour = PingColour(ping.Kind);
            string? tip = lazy ? null : PingKindLabel(ping.Kind) + "\n" + Loc.Tr("By:") + "\t" + ping.SenderName;
            var at = MapScreen(ref frame, new Vector3(ping.X, ping.Y, ping.Z));
            AddMarker(ref frame, "map-ping-" + ping.Id, "SmallPlace",
                new(at.X - size.X / 2, at.Y - size.Y / 2, size.X, size.Y), colour, tooltip: tip,
                nativeTooltip: lazy ? new(NativeTooltipKind.Ping, i) : default);
        }
    }

    /// <summary>
    /// Converts world XZ position to current map viewport screen coordinates for overlays (e.g. animated ping rings in <see cref="Hud.OverviewMapTab"/>).
    /// </summary>
    internal Vector2? ScreenPointOf(Vector3 world, UiRect imageBounds)
    {
        var pt = MapPoint(world);
        return new Vector2(imageBounds.X + pt.X * imageBounds.Width, imageBounds.Y + pt.Y * imageBounds.Height);
    }

    /// <summary>
    /// Colour tint for a <see cref="Simulation.Factions.PingKind"/>.
    /// </summary>
    internal static Vector4 PingColour(Simulation.Factions.PingKind kind) => kind switch
    {
        Simulation.Factions.PingKind.Target => EnemyColour,
        Simulation.Factions.PingKind.Defend => PlayerColour,
        Simulation.Factions.PingKind.Medic => AllyColour,
        _ => CoalitionColour,
    };

    /// <summary>
    /// Localized display label for a <see cref="Simulation.Factions.PingKind"/>.
    /// </summary>
    internal static string PingKindLabel(Simulation.Factions.PingKind kind) => kind switch
    {
        Simulation.Factions.PingKind.Target => Loc.Tr("Target"),
        Simulation.Factions.PingKind.Defend => Loc.Tr("Defend"),
        Simulation.Factions.PingKind.Medic => Loc.Tr("Need medic"),
        _ => Loc.Tr("Rally"),
    };

    /// <summary>
    /// The Faithful map offers pin controls and placement together.
    /// </summary>
    bool FaithfulPinsEnabled(bool multiplayer) => !player.NativeMeitouHud && (multiplayer || SingleplayerMapPins);

    /// <summary>
    /// Adds Faithful UI map filter checkboxes in the top-right corner of the map viewport.
    /// </summary>
    void AddFaithfulFilterCheckboxes(List<UiControl> controls, WorldSnapshot snapshot, float ui)
    {
        bool mp = IsMultiplayer(snapshot);
        bool clans = IsClans(snapshot);
        var items = new List<(string Name, string Label, bool Checked, string? IconGroup)>();
        if (FaithfulPinsEnabled(mp))
        {
            items.Add(("MapFilterOwn", Loc.Tr("Own pins"), ShowOwnPins, null));
            if (clans)
            {
                items.Add(("MapFilterCoalition", Loc.Tr("Coalition"), ShowCoalitionPins, null));
                items.Add(("MapFilterAlly", Loc.Tr("Allies"), ShowAllyPins, null));
                items.Add(("MapFilterOther", Loc.Tr("Other players"), ShowOtherPlayerPins, null));
            }

            items.Add(("MapFilterCustom", Loc.Tr("Custom pins"), ShowCustomPins, null));
            items.Add(("MapFilterPings", Loc.Tr("Pings"), ShowPings, null));
        }

        items.Add(("MapFilterRoads", Loc.Tr("Roads"), ShowRoads, null));
        int tiers = OffersOutpostTiers(snapshot) ? OutpostTiers.Length : 0;
        for (int i = 0; i < tiers; i++)
        {
            var (tier, group) = OutpostTiers[i];
            items.Add(("MapFilterOutpostTier" + tier, Loc.Tr("Tier {1}", tier), ShowsOutpostTier(tier), group));
        }

        float rowH = 22f * ui;
        float pad = 6f * ui;
        float panelW = 162f * ui;
        float panelH = items.Count * rowH + pad * 2f;
        var panelR = new UiRect(_mapViewport.X + _mapViewport.Width - panelW - 10f * ui, _mapViewport.Y + 10f * ui, panelW, panelH);

        controls.Add(new("MapFiltersPanel", "Widget", panelR, "", "", "Kenshi_FloatingPanelSkin", true,
            new Dictionary<string, string>(), Vector4.Zero, Pickable: true, Clip: _mapViewport));

        for (int i = 0; i < items.Count; i++)
        {
            var (name, label, ticked, iconGroup) = items[i];
            var btnR = new UiRect(panelR.X + pad, panelR.Y + pad + i * rowH, panelR.Width - pad * 2f, rowH - 2f * ui);
            var props = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["StateSelected"] = ticked ? "true" : "false",
                ["TextAlign"] = "Left VCenter",
            };
            controls.Add(new(name, "Button", btnR, (ticked ? "[x] " : "[ ] ") + label, name, "Kenshi_TickButton2", true,
                props, Vector4.Zero, Pickable: true, Clip: _mapViewport));

            if (iconGroup is not null)
            {
                float iconBox = 16f * ui;
                var raw = GroupSize(iconGroup);
                float fit = iconBox / MathF.Max(1f, MathF.Max(raw.X, raw.Y));
                float iw = raw.X * fit;
                float ih = raw.Y * fit;
                var iconR = new UiRect(btnR.X + btnR.Width - iconBox * 0.5f - iw * 0.5f - 2f * ui,
                    btnR.Y + (btnR.Height - ih) * 0.5f, iw, ih);
                var tint = ticked ? PlayerColour : PlayerColour with { W = 0.45f };
                var iconProps = new Dictionary<string, string>(4, StringComparer.Ordinal)
                {
                    ["ImageResource"] = "Kenshi_MapMarkers",
                    ["ImageGroup"] = iconGroup,
                    ["ImageName"] = iconGroup,
                    ["Colour"] = FormattableString.Invariant($"{tint.X} {tint.Y} {tint.Z} {tint.W}"),
                };
                controls.Add(new(name + "-icon", "ImageBox", iconR, "", "", "", true, iconProps, Vector4.Zero,
                    Pickable: false, Clip: _mapViewport));
            }
        }
    }

    /// <summary>
    /// Adds the one control the roads and the code mods' lines are painted at, directly over the Faithful map image
    /// (<see cref="DrawFaithfulLines"/>). The network is thousands of segments and the open map is arranged every frame, so a segment is no control
    /// of its own.
    /// </summary>
    void AddFaithfulLines(ref MapFrame frame) =>
        frame.Controls!.Add(new("map-roads", UiPainter.MapRoadsType, _mapViewport, "", "", "", true,
            ReadOnlyDictionary<string, string>.Empty, Vector4.Zero, Pickable: false, Clip: _mapViewport));

    /// <summary>
    /// Queues the roads, when they show, and over them the code mods' lines on <paramref name="overlay"/>, where the map image last stood;
    /// <see cref="UiPainter.MapRoads"/>.
    /// </summary>
    internal void DrawFaithfulLines(DebugOverlay overlay)
    {
        var bounds = _mapView.ImageBounds(_mapViewport);
        if (ShowRoads) DrawFaithfulRoads(overlay, bounds);

        foreach (var line in ModLines()) DrawPolyline(overlay, line.Points, bounds, line.Width * UiScale, line.Colour);
    }

    /// <summary>
    /// Queues the road polylines (and translucent no-build corridors when <c>--no-road-building</c> is active) on <paramref name="overlay"/>.
    /// </summary>
    void DrawFaithfulRoads(DebugOverlay overlay, UiRect bounds)
    {
        var roads = MapRoads?.Invoke();
        if (roads is null || roads.Count == 0) return;

        float roadThickness = Math.Clamp(bounds.Width / 2200f, 1.4f, 3.2f) * UiScale;

        if (player.Session.CurrentSnapshot.Rules.NoRoadBuilding)
        {
            float pxPerUnit = bounds.Width / (2f * MapExtent);
            for (int r = 0; r < roads.Count; r++)
            {
                float widthPx = MathF.Max(3f * UiScale, (roads.WidthOf(r) + 2f * PlacementRules.RoadBlockMargin) * pxPerUnit);
                DrawPolyline(overlay, roads.PointsOf(r), bounds, widthPx, RoadMarginColour);
            }
        }

        for (int r = 0; r < roads.Count; r++) DrawPolyline(overlay, roads.PointsOf(r), bounds, roadThickness, RoadColour);
    }

    /// <summary>
    /// Queues one polyline of world points on <paramref name="overlay"/>, simplified to steps of 3 pixels, without the segments outside the viewport.
    /// </summary>
    void DrawPolyline(DebugOverlay overlay, ReadOnlySpan<Vector2> points, UiRect bounds, float thickness, Vector4 colour)
    {
        if (points.Length < 2) return;

        const float minSegSq = 9f;
        float pad = thickness * 0.5f + 2f;
        var prev = MapScreen2D(bounds, points[0]);
        for (int i = 1; i < points.Length; i++)
        {
            var cur = MapScreen2D(bounds, points[i]);
            bool last = i == points.Length - 1;
            if (!last && Vector2.DistanceSquared(prev, cur) < minSegSq) continue;

            if (SegmentTouchesViewport(prev, cur, _mapViewport, pad))
                overlay.Line(prev.X, prev.Y, cur.X, cur.Y, MathF.Max(1f, thickness), colour);

            prev = cur;
        }
    }

    /// <summary>
    /// Converts a world X/Z coordinate to screen pixels within <paramref name="bounds"/>.
    /// </summary>
    internal static Vector2 MapScreen2D(UiRect bounds, Vector2 worldXz) => new(
        bounds.X + (worldXz.X + MapExtent) / (2f * MapExtent) * bounds.Width,
        bounds.Y + (worldXz.Y + MapExtent) / (2f * MapExtent) * bounds.Height);

    /// <summary>
    /// Whether the bounding box of segment <paramref name="a"/>..<paramref name="b"/> expanded by <paramref name="pad"/> overlaps
    /// <paramref name="viewport"/>.
    /// </summary>
    internal static bool SegmentTouchesViewport(Vector2 a, Vector2 b, UiRect viewport, float pad) =>
        MathF.Max(a.X, b.X) + pad >= viewport.X
        && MathF.Min(a.X, b.X) - pad <= viewport.X + viewport.Width
        && MathF.Max(a.Y, b.Y) + pad >= viewport.Y
        && MathF.Min(a.Y, b.Y) - pad <= viewport.Y + viewport.Height;

    /// <summary>
    /// The colour of one of the viewer's faction's characters: selected, another player's of the faction (<see cref="MemberColour"/>), or the
    /// player's own.
    /// </summary>
    static Vector4 CharacterColour(CharacterSnapshot character, HashSet<CharacterId> others) =>
        character.Selected ? SelectedColour
        : others.Contains(character.Id) ? MemberColour
        : PlayerColour;

    /// <summary>
    /// The colour of another human faction's character: the viewer's standing to that faction (red at war).
    /// </summary>
    Vector4 OtherFactionColour(int faction) => StandingColour(MapFactionOf?.Invoke(MapFactionId?.Invoke(faction))?.Standing);

    /// <summary>
    /// The characters of the viewer's faction that are another player's: selected by another seat of the faction
    /// (<see cref="WorldSnapshot.SeatSelections"/>), or in a squad the faction delegated to other players without the viewer
    /// (<see cref="SquadView.Controllers"/>) or the viewer stepped back from as its owner. Empty in a single player's game.
    /// </summary>
    HashSet<CharacterId> OthersCharacters()
    {
        var snapshot = player.Session.CurrentSnapshot;
        int seat = snapshot.Viewer.SeatId;
        var others = new HashSet<CharacterId>();
        foreach (var selection in snapshot.SeatSelections)
        {
            if (selection.Seat != seat) others.UnionWith(selection.Selected);
        }

        bool owns = ClanSection.OwnsFaction(snapshot);
        foreach (var squad in snapshot.PlayerSquads)
        {
            bool steppedBack = owns && squad.OwnerSteppedBack;
            if (steppedBack || squad.Controllers is { } controllers && !controllers.Contains(seat)) others.UnionWith(squad.Members);
        }

        return others;
    }

    /// <summary>
    /// On the host's or an admin's map, the other clans' characters (<see cref="Multiplayer.HostPlayerMap"/>), coloured by the player's standing to the clan,
    /// each with the clan's players, faction and relation as its tooltip.
    /// </summary>
    void AddOtherClanMarkers(ref MapFrame frame)
    {
        float zoomScale = frame.Level == 0 ? 0.78f : 1f;
        var size = GroupSize("Character") * frame.Ui * zoomScale;
        var clans = player.HostPlayerMap.Clans();
        _nativeClans = clans;
        bool lazy = frame.Icons is not null;

        for (int c = 0; c < clans.Count; c++)
        {
            var clan = clans[c];
            var faction = MapFactionOf?.Invoke(MapFactionId?.Invoke(clan.FactionIndex));
            string? tooltip = lazy ? null : PlaceTooltip(clan.Players, faction, clan.Faction);
            var nativeTip = lazy ? new NativeTooltip(NativeTooltipKind.Clan, c) : default;
            var tint = StandingColour(faction?.Standing);
            for (int i = 0; i < clan.Characters.Count; i++)
            {
                string name = "map-clan-" + clan.FactionIndex + "-" + i;
                var point = new Vector3(clan.Characters[i].X, 0, clan.Characters[i].Y);
                var colour = tint;
                if (!Shown(UiMapMarkerKind.OtherClan, name, point, "Character", ref colour)) continue;

                var at = MapScreen(ref frame, point);
                AddMarker(ref frame, name, "Character", new(at.X - size.X / 2, at.Y - size.Y / 2, size.X, size.Y), colour, tooltip: tooltip,
                    nativeTooltip: nativeTip);
            }
        }
    }

    /// <summary>
    /// The other factions' squads the map tracks (campaign platoons, squads hired by the player), one marker each at its leader, coloured by
    /// its standing: a hired one an ally, else its faction's.
    /// </summary>
    void AddSquadMarkers(ref MapFrame frame, IReadOnlyList<MapSquadSnapshot> squads)
    {
        var size = GroupSize("Character") * frame.Ui;

        foreach (var squad in squads)
        {
            var standing = MapFactionOf?.Invoke(MapFactionId?.Invoke(squad.Faction))?.Standing ?? MapStanding.Neutral;
            var colour = squad.Ally && standing != MapStanding.Player ? AllyColour : StandingColour(standing);
            string name = "map-squad-" + squad.Key;
            var point = new Vector3(squad.Position.X, 0, squad.Position.Y);
            if (!Shown(UiMapMarkerKind.Squad, name, point, "Character", ref colour)) continue;

            var at = MapScreen(ref frame, point);
            AddMarker(ref frame, name, "Character", new(at.X - size.X / 2, at.Y - size.Y / 2, size.X, size.Y), colour);
        }
    }

    /// <summary>
    /// The camera, turned to its view: the angle between the level view direction and -Z, negative towards -X.
    /// </summary>
    void AddCameraMarker(ref MapFrame frame)
    {
        var camera = player.Session.Camera.Current;
        var look = new Vector2(camera.Forward.X, camera.Forward.Z);
        float angle = look.LengthSquared() > 1e-8f ? MathF.Acos(Math.Clamp(-Vector2.Normalize(look).Y, -1, 1)) * (look.X < 0 ? -1 : 1) : 0;
        var size = GroupSize("Camera") * frame.Ui;
        var colour = PlayerColour;
        if (!Shown(UiMapMarkerKind.Camera, "map-camera", camera.Target, "Camera", ref colour)) return;

        var at = MapScreen(ref frame, camera.Target);
        AddMarker(ref frame, "map-camera", "Camera", new(at.X - size.X / 2, at.Y - size.Y / 2, size.X, size.Y), colour, angle);
    }

    /// <summary>
    /// Whether one of the game's own markers shows after the extensions' map marker filters (<see cref="UiRegistration.AddMapMarkerFilter"/>), with
    /// <paramref name="colour"/> set to the tint they leave; nothing is asked without a filter.
    /// </summary>
    bool Shown(UiMapMarkerKind kind, string name, Vector3 at, string group, ref Vector4 colour, CharacterId? character = null, bool selected = false)
    {
        if (!player.HasMapMarkerFilters) return true;

        var ask = new UiMapMarkerAsk(kind, name, new(at.X, at.Z), group, colour, character ?? CharacterId.None, selected);
        if (player.FilterMapMarker(ask) is not { } tint) return false;

        colour = tint;
        return true;
    }

    #endregion

    #region Market and user pins

    /// <summary>
    /// True while the pointer is hovering the map viewport in custom pin placement mode (drives vanilla <c>green</c> pointer, or system crosshair
    /// with Enhanced hardware mouse, on Vulkan and Metal).
    /// </summary>
    internal bool PlacingPinCursor { get; set; }

    /// <summary>
    /// Whether the session is multiplayer (connected to a server or running with multiple player seats/factions); singleplayer hides pin sharing controls.
    /// </summary>
    internal bool IsMultiplayer(WorldSnapshot snapshot) =>
        player.Chat.OnServer || snapshot.Players.Count >= 2 || snapshot.HumanFactions.Count >= 2;

    /// <summary>
    /// Whether the session is running in Clans multiplayer mode (shows coalition, ally and other-player map filters, legend and pin scopes).
    /// </summary>
    internal bool IsClans(WorldSnapshot snapshot) =>
        IsMultiplayer(snapshot) && snapshot.Viewer.Mode == Simulation.Player.PlayerMode.FreeClans;

    /// <summary>
    /// Palette of 5 distinct tints for custom user map pins (<see cref="MapPin.ColourIndex"/>).
    /// </summary>
    internal static readonly Vector4[] PinColours =
    [
        new(0.96f, 0.78f, 0.28f, 1f), // Gold
        new(0.32f, 0.85f, 0.94f, 1f), // Cyan
        new(0.38f, 0.86f, 0.44f, 1f), // Green
        new(0.92f, 0.36f, 0.32f, 1f), // Red
        new(0.76f, 0.52f, 0.96f, 1f), // Violet
    ];

    /// <summary>
    /// Marker tint for pinned market outposts toggled from the Market tab.
    /// </summary>
    internal static readonly Vector4 MarketPinColour = new(0.98f, 0.82f, 0.34f, 1f);

    /// <summary>
    /// Key identifying a pinned outpost from the multiplayer Market tab.
    /// </summary>
    readonly record struct MarketPinKey(int OwnerFaction, int OutpostNumber, string OutpostName);

    /// <summary>
    /// Map of market outposts currently pinned to the map by the local player to the item label pinned for each (null when pinned generically).
    /// </summary>
    readonly Dictionary<MarketPinKey, string?> _pinnedMarketOutposts = [];

    /// <summary>
    /// Screen hit rectangles for visible custom user pins from the most recent map frame.
    /// </summary>
    readonly List<(UiRect Bounds, MapPin Pin)> _userPinHits = [];

    /// <summary>
    /// The most places shared in chat (<see cref="ChatLocation"/>) the map marks at once: the newest.
    /// </summary>
    const int MaxChatPlaces = 8;

    /// <summary>
    /// The seconds the map marks a place shared in chat at full strength after its line arrived, then the seconds it fades out over.
    /// </summary>
    const double ChatPlaceHoldSeconds = 300, ChatPlaceFadeSeconds = 10;

    /// <summary>
    /// The least zoom the map opens at on a place shared in chat (<see cref="FocusPlace"/>): near enough to tell the places around it apart.
    /// </summary>
    const float PlaceZoom = 6;

    /// <summary>
    /// Marker tint for places shared in chat: the colour the chat draws them in (<see cref="ChatInk.OtherMention"/>).
    /// </summary>
    internal static readonly Vector4 ChatPlaceColour = ChatRows.Ink(ChatInk.OtherMention);

    /// <summary>
    /// Screen hit rectangles for the visible places shared in chat from the most recent map frame, each with the pin name it offers.
    /// </summary>
    readonly List<(UiRect Bounds, string Name, Vector2 Place)> _chatPlaceHits = [];

    /// <summary>
    /// The place last opened from a chat link (<see cref="FocusPlace"/>), kept marked until the Map tab closes even if its line has faded out, been
    /// pushed past <see cref="MaxChatPlaces"/>, or its sender left.
    /// </summary>
    Vector2? _focusedChatPlace;

    /// <summary>
    /// Returns the colour for custom pin palette index <paramref name="index"/>.
    /// </summary>
    internal static Vector4 PinColourOf(int index) => PinColours[Math.Clamp(index, 0, PinColours.Length - 1)];

    /// <summary>
    /// Whether <paramref name="listing"/> is currently pinned on the map.
    /// </summary>
    internal bool IsMarketOutpostPinned(MarketOutpostListing listing) =>
        _pinnedMarketOutposts.ContainsKey(new(listing.OwnerFaction, listing.OutpostNumber, listing.OutpostName));

    /// <summary>
    /// Toggles the map pin for market outpost <paramref name="listing"/>, recording <paramref name="itemName"/> when pinning from an item row.
    /// </summary>
    internal void ToggleMarketOutpostPin(MarketOutpostListing listing, string? itemName = null)
    {
        var key = new MarketPinKey(listing.OwnerFaction, listing.OutpostNumber, listing.OutpostName);
        if (_pinnedMarketOutposts.Remove(key)) return;

        _pinnedMarketOutposts[key] = string.IsNullOrEmpty(itemName) ? null : itemName;
    }

    /// <summary>
    /// Pins <paramref name="listing"/> (updating its pinned item label when <paramref name="itemName"/> is provided), switches the Overview to the
    /// Map tab, and centers the map on the outpost.
    /// </summary>
    internal void FocusMarketOutpost(MarketOutpostListing listing, string? itemName = null)
    {
        var key = new MarketPinKey(listing.OwnerFaction, listing.OutpostNumber, listing.OutpostName);
        if (!string.IsNullOrEmpty(itemName)) _pinnedMarketOutposts[key] = itemName;
        else _pinnedMarketOutposts.TryAdd(key, null);

        FocusWorldPosition(listing.Position);
    }

    /// <summary>
    /// Switches the Overview to the Map tab and centers the map on <paramref name="position"/>.
    /// </summary>
    internal void FocusWorldPosition(Vector3 position)
    {
        CenterOnWorld(position);
        if (!MapShown) _focusedOnOpen = true;
        player.FaithfulScreens.Open("overview");
        player.FaithfulScreens.SetTab("overview", "TabsMain", 0);
    }

    /// <summary>
    /// Switches the Overview to the Map tab, zoomed in to at least <see cref="PlaceZoom"/> and centred on a place shared in chat,
    /// <paramref name="position"/>.
    /// </summary>
    internal void FocusPlace(Vector3 position)
    {
        _focusedChatPlace = new(position.X, position.Z);
        _mapView.ZoomTo(Math.Max(_mapView.Zoom, PlaceZoom));
        FocusWorldPosition(position);
    }

    /// <summary>
    /// Returns the currently visible market listings that the player has pinned on the map, each paired with the pinned item label if any.
    /// </summary>
    internal List<(MarketOutpostListing Listing, string? ItemName)> PinnedMarketEntries(WorldSnapshot snapshot)
    {
        if (_pinnedMarketOutposts.Count == 0 || snapshot.MarketListings.Count == 0) return [];

        var list = new List<(MarketOutpostListing Listing, string? ItemName)>();
        for (int i = 0; i < snapshot.MarketListings.Count; i++)
        {
            var listing = snapshot.MarketListings[i];
            var key = new MarketPinKey(listing.OwnerFaction, listing.OutpostNumber, listing.OutpostName);
            if (_pinnedMarketOutposts.TryGetValue(key, out var itemName)) list.Add((listing, itemName));
        }

        return list;
    }

    /// <summary>
    /// Last screen-space hit rectangle of the special clickable Hub restoration badge on the world map (empty when hidden).
    /// </summary>
    UiRect _hubBadgeBounds;

    /// <summary>
    /// Computes the screen-space bounds of the clickable Hub restoration map badge when the Hub project is active, recording it for hit testing.
    /// </summary>
    internal bool TryGetHubMapBadge(UiRect imageBounds, WorldSnapshot snapshot, out UiRect badgeBounds,
        out Simulation.Progression.ProgressionView? projects)
    {
        badgeBounds = default;
        projects = player.Viewer.Projects;
        if (projects is not { Hub: true })
        {
            _hubBadgeBounds = default;
            return false;
        }

        Vector3 hubPos = default;
        bool found = false;
        for (int i = 0; i < snapshot.Sites.Count; i++)
        {
            if (snapshot.Sites[i].Id == Simulation.Progression.HubWorks.Hub)
            {
                hubPos = snapshot.Sites[i].Position;
                found = true;
                break;
            }
        }

        if (!found)
        {
            _hubBadgeBounds = default;
            return false;
        }

        var center = MapScreen2D(imageBounds, new Vector2(hubPos.X, hubPos.Z));
        float ui = UiScale;
        float sz = 28f * ui;
        float offset = 15f * ui;
        badgeBounds = new UiRect(center.X + offset - sz * 0.5f, center.Y - offset - sz * 0.5f, sz, sz);
        _hubBadgeBounds = badgeBounds;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="screenPoint"/> hits the Hub restoration map badge.
    /// </summary>
    internal bool HitTestHubBadge(Vector2 screenPoint) =>
        player.Viewer.Projects is { Hub: true } && _hubBadgeBounds.Width > 0f && _hubBadgeBounds.Contains(screenPoint.X, screenPoint.Y);

    /// <summary>
    /// Returns the custom user pin whose map icon contains <paramref name="screenPoint"/>, or null if none.
    /// </summary>
    internal MapPin? HitTestUserPin(Vector2 screenPoint)
    {
        for (int i = _userPinHits.Count - 1; i >= 0; i--)
        {
            if (_userPinHits[i].Bounds.Contains(screenPoint.X, screenPoint.Y)) return _userPinHits[i].Pin;
        }

        return null;
    }

    /// <summary>
    /// The place shared in chat whose map icon contains <paramref name="screenPoint"/>, with the pin name it offers (<c>{sender}'s location</c>);
    /// null if none.
    /// </summary>
    internal (string Name, Vector2 Place)? HitTestChatPlace(Vector2 screenPoint)
    {
        for (int i = _chatPlaceHits.Count - 1; i >= 0; i--)
        {
            var (bounds, name, place) = _chatPlaceHits[i];
            if (bounds.Contains(screenPoint.X, screenPoint.Y)) return (name, place);
        }

        return null;
    }

    /// <summary>
    /// Adds map markers for every visible market outpost the player toggled from the Market tab.
    /// </summary>
    void AddMarketPins(ref MapFrame frame, WorldSnapshot snapshot)
    {
        if (_pinnedMarketOutposts.Count == 0 || snapshot.MarketListings.Count == 0) return;

        float factor = frame.Level == 0 ? 0.72f : 0.92f;
        var size = GroupSize("Outpost") * frame.Ui * factor;
        bool lazy = frame.Icons is not null;
        for (int i = 0; i < snapshot.MarketListings.Count; i++)
        {
            var listing = snapshot.MarketListings[i];
            if (!IsMarketOutpostPinned(listing)) continue;

            var centre = MapScreen(ref frame, listing.Position);
            var box = new UiRect(centre.X - size.X / 2, centre.Y - size.Y / 2, size.X, size.Y);
            string id = "map-market-" + i.ToString(CultureInfo.InvariantCulture);
            AddMarker(ref frame, id, "Outpost", box, MarketPinColour, tooltip: lazy ? null : MarketPinTooltip(listing),
                nativeTooltip: lazy ? new(NativeTooltipKind.Market, i) : default);
            AddLabel(ref frame, id + "-label", listing.OutpostName, new(centre.X, box.Y + box.Height + MathF.Round(3.2f * frame.Ui)),
                MarketPinColour);
        }
    }

    /// <summary>
    /// Number of columns in the map market tooltip's item grid.
    /// </summary>
    internal const int MarketTooltipCols = 5;

    /// <summary>
    /// Maximum total items shown across Sells and Buys in a map market tooltip (two rows of five).
    /// </summary>
    internal const int MaxMarketTooltipItems = 10;

    /// <summary>
    /// Returns the market listing associated with <paramref name="icon"/> (pinned market marker, player outpost, or player-owned twin town), or
    /// <see langword="null"/> when none applies.
    /// </summary>
    internal static MarketOutpostListing? ResolveMarketListing(in NativeMapIcon icon, WorldSnapshot snapshot)
    {
        var tip = icon.Tooltip;
        return tip.Kind switch
        {
            NativeTooltipKind.Market => (uint)tip.Index < (uint)snapshot.MarketListings.Count
                ? snapshot.MarketListings[tip.Index]
                : null,
            NativeTooltipKind.Outpost => (uint)tip.Index < (uint)snapshot.Outposts.Count
                ? MarketListingForOutpost(snapshot, snapshot.Outposts[tip.Index])
                : null,
            NativeTooltipKind.Town => MarketListingForTown(snapshot, tip.Index),
            _ => null,
        };
    }

    /// <summary>
    /// Returns the visible market listing for player outpost <paramref name="outpost"/>, or <see langword="null"/> if none exists.
    /// </summary>
    internal static MarketOutpostListing? MarketListingForOutpost(WorldSnapshot snapshot, OutpostSnapshot outpost)
    {
        var listings = snapshot.MarketListings;
        for (int i = 0; i < listings.Count; i++)
        {
            var l = listings[i];
            if (l.OutpostNumber == outpost.Number && l.OwnerFaction == outpost.Owner)
                return l;
        }

        return null;
    }

    /// <summary>
    /// Returns the visible market listing for placed town <paramref name="townIndex"/> when it has a player-owned twin outpost with shop orders.
    /// </summary>
    internal static MarketOutpostListing? MarketListingForTown(WorldSnapshot snapshot, int townIndex)
    {
        var outposts = snapshot.Outposts;
        for (int i = 0; i < outposts.Count; i++)
        {
            var o = outposts[i];
            if (o.Twin && o.Site == townIndex) return MarketListingForOutpost(snapshot, o);
        }

        return null;
    }

    /// <summary>
    /// Partitions <paramref name="listing"/>'s orders into sell and buy previews capped at <see cref="MaxMarketTooltipItems"/> total items,
    /// keeping both sections represented when both exist.
    /// </summary>
    internal static (List<MarketOrderEntry> Sells, List<MarketOrderEntry> Buys, int Remaining) SelectMarketPreviewOrders(
        MarketOutpostListing listing)
    {
        var allSells = new List<MarketOrderEntry>();
        var allBuys = new List<MarketOrderEntry>();
        for (int i = 0; i < listing.Orders.Count; i++)
        {
            var o = listing.Orders[i];
            if (o.IsBuyOrder) allBuys.Add(o);
            else allSells.Add(o);
        }

        int sellLimit = allBuys.Count == 0
            ? Math.Min(allSells.Count, MaxMarketTooltipItems)
            : allSells.Count == 0
                ? 0
                : Math.Min(allSells.Count, Math.Max(MarketTooltipCols, MaxMarketTooltipItems - allBuys.Count));
        int buyLimit = Math.Min(allBuys.Count, MaxMarketTooltipItems - sellLimit);

        if (sellLimit < allSells.Count) allSells.RemoveRange(sellLimit, allSells.Count - sellLimit);
        if (buyLimit < allBuys.Count) allBuys.RemoveRange(buyLimit, allBuys.Count - buyLimit);

        int remaining = Math.Max(0, listing.Orders.Count - allSells.Count - allBuys.Count);
        return (allSells, allBuys, remaining);
    }

    /// <summary>
    /// Builds a multi-line tooltip for a market outpost listing (used by the Faithful UI), grouped into Sells and Buys and capped at
    /// <see cref="MaxMarketTooltipItems"/> entries.
    /// </summary>
    static string MarketPinTooltip(MarketOutpostListing listing)
    {
        var lines = new List<string>
        {
            listing.OutpostName,
            Loc.Tr("Owner:") + "\t" + listing.OwnerName,
            Loc.Tr("Coords:") + "\t" + FormatCoords(listing.Position.X, listing.Position.Z),
        };

        var (sells, buys, remaining) = SelectMarketPreviewOrders(listing);
        if (sells.Count > 0)
        {
            lines.Add(Loc.Tr("Sells:"));
            for (int i = 0; i < sells.Count; i++) lines.Add(FormatOrderTooltipLine(sells[i]));
        }

        if (buys.Count > 0)
        {
            lines.Add(Loc.Tr("Buys:"));
            for (int i = 0; i < buys.Count; i++) lines.Add(FormatOrderTooltipLine(buys[i]));
        }

        if (remaining > 0) lines.Add(Loc.Tr("and {1} more", remaining));

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Formats a single market order row for the Faithful UI text tooltip.
    /// </summary>
    static string FormatOrderTooltipLine(MarketOrderEntry order)
    {
        string qty = order.IsBuyOrder
            ? "c." + order.Price.ToString(CultureInfo.InvariantCulture) + " x " + order.Count.ToString(CultureInfo.InvariantCulture)
            : "c." + order.Price.ToString(CultureInfo.InvariantCulture) + " (x" + order.Count.ToString(CultureInfo.InvariantCulture) + ")";
        string label = order.QualityTag.Length > 0 ? order.ItemName + " [" + order.QualityTag + "]" : order.ItemName;
        return label + "\t" + qty;
    }

    /// <summary>
    /// Adds map markers and labels for all visible custom user pins (<see cref="WorldSnapshot.MapPins"/>).
    /// </summary>
    void AddUserPins(ref MapFrame frame, WorldSnapshot snapshot)
    {
        _userPinHits.Clear();
        var pins = snapshot.MapPins;
        if (pins.Count == 0) return;

        bool multiplayer = IsMultiplayer(snapshot);
        bool lazy = frame.Icons is not null;
        var size = PinSize(ref frame);
        for (int i = 0; i < pins.Count; i++)
        {
            var pin = pins[i];
            var colour = PinColourOf(pin.ColourIndex);
            var centre = MapScreen(ref frame, new(pin.X, 0f, pin.Z));
            var box = new UiRect(centre.X - size.X / 2, centre.Y - size.Y / 2, size.X, size.Y);
            string id = "map-pin-" + pin.Id.ToString(CultureInfo.InvariantCulture);
            AddMarker(ref frame, id, "SmallPlace", box, colour, tooltip: lazy ? null : UserPinTooltip(pin, multiplayer),
                nativeTooltip: lazy ? new(NativeTooltipKind.UserPin, i) : default);
            AddLabel(ref frame, id + "-label", pin.Name, new(centre.X, box.Y + box.Height + MathF.Round(3.2f * frame.Ui)), colour);
            _userPinHits.Add((box, pin));
        }
    }

    /// <summary>
    /// The size of a pin's marker (<c>SmallPlace</c>), smaller at the least zoom level.
    /// </summary>
    Vector2 PinSize(ref MapFrame frame) => GroupSize("SmallPlace") * frame.Ui * (frame.Level == 0 ? 0.72f : 0.92f);

    /// <summary>
    /// Adds map markers, labelled with their senders, for the newest places shared in the chat's lines (<see cref="ChatLocation"/>), fading out
    /// <see cref="ChatPlaceHoldSeconds"/> after their line arrived.
    /// </summary>
    void AddChatPlaces(ref MapFrame frame)
    {
        _chatPlaceHits.Clear();
        var size = PinSize(ref frame);
        bool lazy = frame.Icons is not null;
        var online = OnlineNames(player.Session.CurrentSnapshot);
        foreach (var (sender, place, alpha) in SharedPlaces(player.Chat.Log.Lines, online, _focusedChatPlace))
        {
            var centre = MapScreen(ref frame, new(place.X, 0f, place.Y));
            var box = new UiRect(centre.X - size.X / 2, centre.Y - size.Y / 2, size.X, size.Y);
            var colour = ChatPlaceColour with { W = ChatPlaceColour.W * alpha };
            string name = Loc.Tr("{1}'s location", sender);
            int idx = _chatPlaceHits.Count;
            string id = "map-chat-place-" + idx.ToString(CultureInfo.InvariantCulture);
            AddMarker(ref frame, id, "SmallPlace", box, colour, tooltip: lazy ? null : ChatPlaceTooltip(name, place),
                nativeTooltip: lazy ? new(NativeTooltipKind.ChatPlace, idx) : default);
            AddLabel(ref frame, id + "-label", sender, new(centre.X, box.Y + box.Height + MathF.Round(3.2f * frame.Ui)), colour);
            _chatPlaceHits.Add((box, name, place));
        }
    }

    /// <summary>
    /// The names of the seats held now (not away): a place shared by a player who has left is no longer marked.
    /// </summary>
    static HashSet<string> OnlineNames(WorldSnapshot snapshot) =>
        [.. snapshot.Players
            .Where(static s => !s.Away)
            .Select(static s => s.Name)];

    /// <summary>
    /// The newest <see cref="MaxChatPlaces"/> different places shared in <paramref name="lines"/>, newest first, each with its sender and how
    /// strongly it shows: only lines not yet faded out, of the server or of a sender in <paramref name="online"/>, plus <paramref name="focused"/>
    /// (a place just opened from a chat link) at full strength when not already listed.
    /// </summary>
    static List<(string Sender, Vector2 Place, float Alpha)> SharedPlaces(IReadOnlyList<ChatEntry> lines, HashSet<string> online, Vector2? focused)
    {
        var found = new List<(string Sender, Vector2 Place, float Alpha)>();
        for (int i = lines.Count - 1; i >= 0 && found.Count < MaxChatPlaces; i--)
        {
            var line = lines[i];
            float alpha = ChatLog.FadeOf(line, ChatPlaceHoldSeconds, ChatPlaceFadeSeconds);

            // The lines are in arrival order: the older ones have faded out too.
            if (alpha <= 0) break;
            if (!line.IsServer && !online.Contains(line.Sender)) continue;

            foreach (var span in line.Mentions)
            {
                if (span.Place is { } place && found.Count < MaxChatPlaces && !found.Exists(f => f.Place == place))
                    found.Add((line.Sender, place, place == focused ? 1f : alpha));
            }
        }

        if (focused is { } target && !found.Exists(f => f.Place == target) && SenderOfPlace(lines, target) is { } sender)
            found.Add((sender, target, 1f));

        return found;
    }

    /// <summary>
    /// The sender of the newest line in <paramref name="lines"/> that shares <paramref name="place"/>, or null if none.
    /// </summary>
    static string? SenderOfPlace(IReadOnlyList<ChatEntry> lines, Vector2 place)
    {
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            foreach (var span in line.Mentions)
            {
                if (span.Place == place) return line.Sender;
            }
        }

        return null;
    }

    /// <summary>
    /// The tooltip of a place shared in chat: its name and coordinates and, on the Meitou map where a click adds it as a pin, so.
    /// </summary>
    string ChatPlaceTooltip(string name, Vector2 place)
    {
        string text = name + "\n" + Loc.Tr("Coords:") + "\t" + FormatCoords(place.X, place.Y);
        return player.NativeMeitouHud ? text + "\n" + Loc.Tr("Click to add it as a pin.") : text;
    }

    /// <summary>
    /// Builds a tooltip for a custom user map pin showing its name, coordinates, and (in multiplayer) sharing scope and author.
    /// </summary>
    static string UserPinTooltip(MapPin pin, bool multiplayer)
    {
        string text = pin.Name + "\n" + Loc.Tr("Coords:") + "\t" + FormatCoords(pin.X, pin.Z);
        if (!multiplayer) return text;

        string scope = ScopeLabel(pin.Scope);
        string author = string.IsNullOrEmpty(pin.OwnerName) ? "-" : pin.OwnerName;
        return text
            + "\n" + Loc.Tr("Shared:") + "\t" + scope
            + "\n" + Loc.Tr("By:") + "\t" + author;
    }

    /// <summary>
    /// Localized display label for a <see cref="MapPinScope"/>.
    /// </summary>
    internal static string ScopeLabel(MapPinScope scope) => scope switch
    {
        MapPinScope.Private => Loc.Tr("Only me"),
        MapPinScope.Faction => Loc.Tr("My faction"),
        MapPinScope.Allies => Loc.Tr("Allies"),
        MapPinScope.Coalition => Loc.Tr("Coalition"),
        _ => Loc.Tr("Only me"),
    };

    /// <summary>
    /// Formats integer world X and Z coordinates for tooltips and map readouts.
    /// </summary>
    internal static string FormatCoords(float x, float z) =>
        string.Create(CultureInfo.InvariantCulture, $"X: {(int)MathF.Round(x)}, Z: {(int)MathF.Round(z)}");

    #endregion

    #region Item right clicks

    /// <summary>
    /// The names of the towns a map item (by record id) would reveal now, null for an item that is not a map; the host sets it.
    /// </summary>
    public Func<string, IReadOnlyList<string>?>? MapItemTowns { get; set; }

    /// <summary>
    /// Whether a record id names a RESEARCH (a blueprint carries its research as its material); the host sets it.
    /// </summary>
    public Func<string, bool>? IsResearch { get; set; }

    /// <summary>
    /// A map item's tooltip lines: what a right click would add to the map, or that it is all known (docs/game/ui-screens.md "Map").
    /// </summary>
    internal string? MapItemCaption(string record)
    {
        if (MapItemTowns?.Invoke(record) is not { } towns) return null;
        if (towns.Count == 0) return "[Location already known]";

        return "[Right-click to learn new map locations]\nTowns:\n" + string.Join("\n",
            towns.GroupBy(t => t).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key));
    }

    /// <summary>
    /// A worn lock cannot be transferred. Start its hold before quick moves, including in a loot or pinned window.
    /// </summary>
    bool ShackleRightClick(Vector2 p, string screen, UiControl control)
    {
        if (!control.Properties.TryGetValue("InventoryItem", out var index)) return false;
        if (player.InventoryWindows.WindowCharacter(screen) is not { ItemGrid: { } grid } wearer) return false;

        int slot = int.Parse(index, CultureInfo.InvariantCulture);
        var item = grid.Items.FirstOrDefault(i => i.Index == slot);
        return item?.Lock is { LockedOn: true } && player.ContextMenuWindow.ShacklePress(p, wearer.Id, item.Section);
    }

    /// <summary>
    /// A right click on an item of the shown inventory (the original's release handler <c>FUN_140714a20</c>, <b>Observed</b> by decompile): while a
    /// trade is open it moves one unit to the other side, buying a stock item or selling the customer's own; with Shift all the units (the original
    /// repeats the move until one fails, here the sim's affordable and fits clamp ends it), out of a shown machine of the player's too
    /// (<see cref="InventoryWindows.MachineSale"/>). With another window open it moves to it
    /// (<see cref="WindowRightClick"/>). With only the character's own windows open a map item is read (<see cref="ReadMapItem"/>); anything else is
    /// equipped, taken off, fitted or moved between the grid and the open bag, money turned into cats (<see cref="QuickMoveItem"/>); with another
    /// character's window open it moves there.
    /// </summary>
    internal bool InventoryRightClick(Vector2 p, bool shift)
    {
        if (!player.UiVisible) return false;
        if (player.Frontend.PendingConfirmation is not null)
            return true;   // an open question (the fencing prompt) swallows the click, as the original's pending state does
        if (player.FaithfulScreens.HitTest(p) is not { } picked || !picked.Control.Enabled) return false;
        if (ShackleRightClick(p, picked.Screen, picked.Control)) return true;

        var trade = player.Session.CurrentSnapshot.Trade;

        if (trade is not null && picked.Control.Properties.TryGetValue("TradeItem", out var stockIndex))
        {
            if (trade.Stock.FirstOrDefault(i => i.Index == int.Parse(stockIndex, CultureInfo.InvariantCulture)) is not { } stock)
                return false;

            if (ReadsInPlace(stock.Record, stock.Material))
            {
                ReadInPlace(trade.Customer, ItemOwner.Stock, stock.Token);
                return true;
            }

            var into = player.InventoryWindows.InventoryOwner()?.Id ?? CharacterId.None;

            player.Say(new BuyItem(stock.Token, shift ? stock.Quantity : 1)
            {
                Tick = player.Session.CommandTick,
                Equip = true,
                IntoBag = !into.IsNone && player.InventoryWindows.BagShown(into),
                Into = into,
            });
            return true;
        }

        if (trade is not null && player.InventoryWindows.MachineSale(picked.Screen, picked.Control, shift) is { } sale)
        {
            player.Say(sale);
            return true;
        }

        if (trade is null && WindowRightClick(picked.Screen, picked.Control, shift)) return true;

        if (player.InventoryWindows.IsLootWindow(picked.Screen) || !picked.Control.Properties.TryGetValue("InventoryItem", out var index)
            || player.InventoryWindows.WindowCharacter(picked.Screen) is not { ItemGrid: { } grid } lead)
        {
            return false;
        }

        var item = grid.Items.FirstOrDefault(i => i.Index == int.Parse(index, CultureInfo.InvariantCulture));
        if (item is null) return false;

        var token = InventoryItemToken.Of(item);

        if (trade is not null && lead.IsPlayer && InventoryCommands.IsMovableSection(item.Section))
        {
            player.TradeWindows.Sell(trade, lead.Id, token, shift ? item.Quantity : 1, null, 0);
            return true;
        }

        if (trade is null && OtherCharacterWindow(picked.Screen, lead.Id) is { } other)
        {
            if (!InventoryCommands.IsMovableSection(item.Section)) return false;

            bool otherBag = player.InventoryWindows.BagShown(other);
            player.Say(new QuickMoveItem(lead.Id, token, shift, false) { Tick = player.Session.CommandTick, Into = other, IntoBag = otherBag });
            return true;
        }

        if (MapItemTowns?.Invoke(item.Record) is not null)
            player.Say(new ReadMapItem(lead.Id, token) { Tick = player.Session.CommandTick });
        else player.Say(new QuickMoveItem(lead.Id, token, shift, player.InventoryWindows.BagShown(lead.Id)) { Tick = player.Session.CommandTick });

        return true;
    }

    /// <summary>
    /// Whether a right click reads the item of <paramref name="record"/> and <paramref name="material"/> where it lies: the server's Learn in place
    /// rule is on and the item is a blueprint (its material is the research) or a map item (its record is the map; its material is empty)
    /// (docs/game/loot-recovery.md "Learn in place").
    /// </summary>
    bool ReadsInPlace(string record, string material) =>
        player.Session.CurrentSnapshot.Rules.LearnInPlace && (IsResearch?.Invoke(material) == true || MapItemTowns?.Invoke(record) is not null);

    /// <summary>
    /// Reads the blueprint or map item <paramref name="token"/> of <paramref name="from"/>'s window in place, for <paramref name="reader"/>'s faction.
    /// </summary>
    void ReadInPlace(CharacterId reader, ItemOwner from, InventoryItemToken token) =>
        player.Say(new ReadBlueprint(reader, from, token) { Tick = player.Session.CommandTick });

    /// <summary>
    /// The other player character whose window a right click in <paramref name="screen"/> moves to (the inventory or a pinned one,
    /// docs/game/ui-screens.md section 6): of several, the one on top (engine choice); null when only <paramref name="own"/>'s windows are open.
    /// </summary>
    CharacterId? OtherCharacterWindow(string screen, CharacterId own) =>
        InventoryWindows.IsCharacterWindow(screen) ? TopCharacterWindow(withInventory: true, own)?.Id : null;

    /// <summary>
    /// The character of the open character window on top, the pinned ones and, <paramref name="withInventory"/>, the inventory, other than
    /// <paramref name="except"/>'s; null when none is open.
    /// </summary>
    CharacterSnapshot? TopCharacterWindow(bool withInventory, CharacterId except)
    {
        var open = player.FaithfulScreens.OpenScreens;

        for (int i = open.Count - 1; i >= 0; i--)
        {
            if ((withInventory && open[i] == "inventory" || InventoryWindows.IsPinnedInventory(open[i]))
                && player.InventoryWindows.WindowCharacter(open[i]) is { } other && other.Id != except)
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>
    /// The character a right click in <paramref name="screen"/> moves between with a machine, storage, container or loot window: the inventory's for a
    /// click in the inventory or its bag; for a click in one of those other windows the inventory's while it is open, else the pinned window's on
    /// top (the original links every inventory window, <c>FUN_140714a20</c>; the pinned one on top is an engine choice). Null otherwise, also for a
    /// click in a pinned window, which goes to another character's window or stays its own (<see cref="InventoryRightClick"/>).
    /// </summary>
    CharacterSnapshot? WindowPartner(string screen)
    {
        var windows = player.InventoryWindows;
        bool inventory = player.FaithfulScreens.IsOpen("inventory");
        if (InventoryWindows.IsCharacterWindow(screen)) return inventory && screen is "inventory" or "bag" ? windows.InventoryOwner() : null;
        if (inventory && windows.InventoryOwner() is { } owner) return owner;

        return TopCharacterWindow(withInventory: false, CharacterId.None);
    }

    /// <summary>
    /// A right click on an item while a character window and another item window are open (the original's release handler
    /// <c>FUN_140714a20</c>, move <c>FUN_140713d20</c>): one unit goes to the other window, with Shift the whole stack (the original repeats the
    /// one-unit move until it fails); into a character, its open bag window first, then its slots, then its grid
    /// (<see cref="InventoryCommands.MoveInto"/>). Between <see cref="WindowPartner"/>'s character (the inventory's, or a pinned one's) and the shown
    /// machine, storage or container window, or the open loot (true: taken).
    /// </summary>
    bool WindowRightClick(string screen, UiControl control, bool shift)
    {
        int count = shift ? 0 : 1;
        if (WindowPartner(screen) is not { ItemGrid: { } grid } lead) return false;

        // An item of a machine window comes out of that window's machine; the inventory's go to the shown (target) window.
        string machineScreen = ProductionWindows.IsMachineScreen(screen) ? screen : "storage";
        var shown = player.Production.Machine(player.Production.SiteOf(machineScreen));
        bool own = machineScreen.EndsWith(ProductionWindows.OwnSuffix, StringComparison.Ordinal);
        var machine = shown is not null && player.FaithfulScreens.IsOpen(ProductionWindows.ScreenFor(shown, own)) ? shown : null;

        // The loot's partner is the shown character, the looter or one selected after it (the original's window pair, Observed).
        var looter = player.Session.CurrentSnapshot.LootOpener;
        bool loot = player.FaithfulScreens.IsOpen("loot") && !looter.IsNone;

        if (machine is not null && control.Properties.TryGetValue("MachineItem", out var raw))
        {
            int code = int.Parse(raw, CultureInfo.InvariantCulture);
            var stored = code >= 1000 ? machine.Storage?.Items.FirstOrDefault(i => i.Index == code - 1000) : null;
            if (stored is not null && ReadsInPlace(stored.Record, stored.Material))
            {
                ReadInPlace(lead.Id, ItemOwner.AtSite(machine.Site), Token(stored));
                return true;
            }

            player.Say(new TakeFromMachine(lead.Id, machine.Site, code >= 1000 ? -1 : code - 10, Math.Max(0, code - 1000), Count: count)
            {
                Tick = player.Session.CommandTick,
                BagFirst = player.InventoryWindows.BagShown(lead.Id),
            });
            return true;
        }

        if (!control.Properties.TryGetValue("InventoryItem", out var index)) return false;

        int at = int.Parse(index, CultureInfo.InvariantCulture);

        if (player.InventoryWindows.IsLootWindow(screen))
        {
            if (!loot || player.TradeWindows.LootBody()?.ItemGrid?.Items.FirstOrDefault(i => i.Index == at) is not { } looted)
                return false;

            if (ReadsInPlace(looted.Record, looted.Material))
            {
                ReadInPlace(looter, ItemOwner.Of(player.TradeWindows.LootBody()!.Id), Token(looted));
                return true;
            }

            player.Say(new TakeLootItem(Token(looted))
            {
                Tick = player.Session.CommandTick,
                Receiver = lead.Id == looter ? CharacterId.None : lead.Id,
                Count = count,
                BagFirst = player.InventoryWindows.BagShown(lead.Id),
            });
            return true;
        }

        if (screen is not ("inventory" or "bag") || grid.Items.FirstOrDefault(i => i.Index == at) is not { } item
            || !InventoryCommands.IsMovableSection(item.Section))
        {
            return false;
        }

        // The looter's items go to the loot before a machine; another character's go to a shown machine first, as before it could use the loot.
        if (loot && (lead.Id == looter || machine is null))
        {
            player.Say(new PutLootItem(lead.Id, Token(item))
            {
                Tick = player.Session.CommandTick,
                Count = count,
                BagFirst = player.FaithfulScreens.IsOpen("loot-bag"),
            });
            return true;
        }

        if (machine is null) return false;

        bool inputs = machine.Inputs.Count > 0 || !machine.HasStorage;
        int slot = inputs ? machine.Inputs.ToList().FindIndex(i => i.Item == item.Record) : -1;
        if (inputs && slot < 0) return true;   // no input takes it

        player.Say(new PutInMachine(lead.Id, Token(item), machine.Site, slot, -1, 0, count) { Tick = player.Session.CommandTick });
        return true;

        static InventoryItemToken Token(InventoryItemView i) => InventoryItemToken.Of(i);
    }

    #endregion
}
