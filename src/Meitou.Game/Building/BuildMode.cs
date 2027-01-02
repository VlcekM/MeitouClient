using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Editor;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using EngineKey = Meitou.Game.Host.Input.Key;

namespace Meitou.Game.Building;

/// <summary>
/// Build mode (docs/game/buildings-production.md "Placement" and "Build menu", docs/simulation.md "Buildings"): B opens <c>Kenshi_BuildWindow</c>
/// (categories, groups, the stats, Confirm / Undo / Build, the floor arrows) and a ghost of the chosen building follows the cursor on the terrain,
/// green where <see cref="PlacementCheck"/> allows it and red where not, with the original's message. A click (or the build map's apply key) queues
/// the ghost, Confirm sends the queue as <see cref="PlaceBuildings"/> and leaves build mode. The ghost's controls are the build map's keys at the
/// documented speeds. Right-clicking a site with characters selected orders them to build it; the context menu offers Dismantle.
/// </summary>
sealed class BuildMode(PlayerInterface player)
{
    #region State

    /// <summary>
    /// Rotation per second (degrees), move up and down per second (units; with the slow modifier, <see cref="SlowMove"/>) and the tilt factor's
    /// change per second (docs/game/buildings-production.md "Controls").
    /// </summary>
    public const float RotateDegreesPerSecond = 80, MoveUnitsPerSecond = 60, SlowMove = 6, TiltPerSecond = 1, DefaultTilt = 0.2f;
    /// <summary>
    /// The ghost's height offset is reset above this (<b>Verified</b>, the original's control code).
    /// </summary>
    const float MaxLift = 1000;
    /// <summary>
    /// Mouse adjustment per pixel: height in world units and the terrain tilt factor (engine choices).
    /// </summary>
    const float MouseLiftPerPixel = 0.25f, MouseTiltPerPixel = 0.005f;
    /// <summary>
    /// How far below the ceiling a <c>ceiling placement</c> ghost's origin hangs (docs/game/buildings-production.md "Placement": 1 below the upward
    /// ray's hit).
    /// </summary>
    const float CeilingHang = 1;
    /// <summary>
    /// How far above a piece of furniture's hit the ray down to the floor under it starts, and how far it reaches (engine choices: past a table's
    /// top, down past its legs to the floor it stands on).
    /// </summary>
    const float FurnitureFloorProbe = 0.5f, FurnitureFloorReach = 200;

    /// <summary>
    /// The host's building services (data, menu, placement checks); null until the host sets them, and build mode does not open without them.
    /// </summary>
    internal BuildServices? Services;
    /// <summary>
    /// Whether build mode is open.
    /// </summary>
    internal bool Active;
    /// <summary>
    /// Whether build mode paused a running game: leaving it resumes the speed the player had. Build mode paused a running game (the original's
    /// requested pause, FUN_1404e65e0): leaving it resumes the speed the player had.
    /// </summary>
    bool _buildPausedGame;
    /// <summary>
    /// The building category chosen in the menu; null until one is chosen after opening the window.
    /// </summary>
    string? _buildCategory;
    /// <summary>
    /// The search row over the window, which filters the lists.
    /// </summary>
    internal readonly BuildSearchBar Search = new(player);
    /// <summary>
    /// The interactive X/Y/Z translation gizmo, precision mode, and direct deletion state for Meitou build mode.
    /// </summary>
    internal readonly BuildGizmo Gizmo = new(player);
    /// <summary>
    /// The index of the chosen group in its category's list.
    /// </summary>
    int _buildGroup;

    /// <summary>
    /// A right click dropped the held building: no building is held until one is chosen from the lists again (<c>FUN_1404e27e0</c>).
    /// </summary>
    internal bool BuildDiscarded;
    /// <summary>
    /// Which member of the group is chosen (null: its default pick).
    /// </summary>
    internal BuildingBuildData? BuildMember;
    /// <summary>
    /// The ghosts placed and not yet confirmed, sent as one order on Confirm.
    /// </summary>
    internal readonly List<QueuedGhost> BuildQueue = [];

    /// <summary>
    /// Reversible build-mode actions for Undo (<c>Ctrl+Z</c> / <c>Backspace</c>) and Redo (<c>Ctrl+Y</c> / <c>Ctrl+Shift+Z</c>).
    /// </summary>
    abstract record BuildEdit;

    /// <summary>
    /// Adding one queued ghost at <paramref name="Index"/>.
    /// </summary>
    sealed record QueueAddEdit(int Index, QueuedGhost Ghost) : BuildEdit;

    /// <summary>
    /// Removing one queued ghost from <paramref name="Index"/>.
    /// </summary>
    sealed record QueueRemoveEdit(int Index, QueuedGhost Ghost) : BuildEdit;

    /// <summary>
    /// Moving or rotating a queued ghost at <paramref name="Index"/> via the gizmo.
    /// </summary>
    sealed record QueueMoveEdit(int Index, QueuedGhost Before, QueuedGhost After) : BuildEdit;

    /// <summary>
    /// Relocating an already-placed player building or furniture piece via the gizmo.
    /// </summary>
    sealed record SiteMoveEdit(string SiteId, Vector3 BeforePos, Quaternion BeforeRot, int BeforeFloor, string? BeforeParent, bool BeforeOutside,
        Vector3 AfterPos, Quaternion AfterRot, int AfterFloor, string? AfterParent, bool AfterOutside) : BuildEdit;

    /// <summary>
    /// Relocating a session-placed level-editor building via the gizmo (key may change if the move crossed a zone boundary).
    /// </summary>
    sealed record LevelMoveEdit(string InitialKey, Vector3 BeforePos, Quaternion BeforeRot, Vector3 AfterPos, Quaternion AfterRot) : BuildEdit
    {
        /// <summary>
        /// The building's key now (a move into another zone gives it a new one).
        /// </summary>
        public string Key = InitialKey;
    }

    /// <summary>
    /// Undo and redo history stacks for the active build session (cleared when entering, leaving, or confirming build mode).
    /// </summary>
    readonly List<BuildEdit> _undoStack = [], _redoStack = [];
    /// <summary>
    /// Active click-and-drag placement rotation: locks the building's world anchor where the left button was pressed while dragging rotates yaw.
    /// </summary>
    sealed class PlaceDragState
    {
        /// <summary>
        /// Building being placed when the press began.
        /// </summary>
        public required BuildingBuildData Building;

        /// <summary>
        /// World ray captured at mouse press so <see cref="PlaceGhost"/> re-evaluates the exact anchor point while rotating.
        /// </summary>
        public (Vector3 Origin, Vector3 Direction) Ray;

        /// <summary>
        /// Terrain hit captured at mouse press.
        /// </summary>
        public Vector3 TerrainHit;

        /// <summary>
        /// World position of the ghost when the press began (horizontal rotation pivot).
        /// </summary>
        public Vector3 Anchor;

        /// <summary>
        /// Screen pixel where the left button was pressed.
        /// </summary>
        public Vector2 StartScreen;

        /// <summary>
        /// Ghost yaw (radians) when the press began.
        /// </summary>
        public float StartYaw;

        /// <summary>
        /// Unsnapped accumulated yaw (radians) during the drag so grid-snapped angle steps stay smooth without drift.
        /// </summary>
        public float RawYaw;

        /// <summary>
        /// Last ground-plane angle from <see cref="Anchor"/> to the cursor; null until dragging begins.
        /// </summary>
        public float? LastCursorAngle;

        /// <summary>
        /// Last pointer X used as a fallback when the cursor is near the pivot or parallel to the ground plane.
        /// </summary>
        public float LastMouseX;

        /// <summary>
        /// True once the pointer moved past the click-vs-drag threshold.
        /// </summary>
        public bool Rotated;
    }

    /// <summary>
    /// Active click-and-drag placement rotation state; null when not holding left mouse to place/rotate a building.
    /// </summary>
    PlaceDragState? _placeDrag;

    /// <summary>
    /// Whether a click-and-drag placement is currently in progress.
    /// </summary>
    internal bool PlaceDragging => _placeDrag is not null;

    /// <summary>
    /// Whether the active placement drag has moved past the threshold and is actively rotating the ghost.
    /// </summary>
    internal bool PlaceDragRotated => _placeDrag is { Rotated: true };

    /// <summary>
    /// Locked world anchor of the building during a click-and-drag rotation; null when not dragging.
    /// </summary>
    internal Vector3? PlaceDragAnchor => _placeDrag?.Anchor;

    /// <summary>
    /// Current ghost yaw normalized to <c>[0, 360)</c> degrees for UI readouts.
    /// </summary>
    internal float GhostYawDegrees => ((_ghostYaw * 180f / MathF.PI) % 360f + 360f) % 360f;

    /// <summary>
    /// Whether holding a non-wall building that supports click-and-drag placement rotation.
    /// </summary>
    internal bool CanDragRotate => Active && WallLine is null && CurrentBuilding() is { LinksTogether: false } && !Gizmo.Dragging;

    /// <summary>
    /// The ghost's turn (degrees), lift over where the cursor meets (units) and tilt factor.
    /// </summary>
    float _ghostYaw, _ghostLift, _ghostTilt = DefaultTilt;
    /// <summary>
    /// What the ghost last stood on: the terrain, a raised walkway or a building's floor.
    /// </summary>
    (bool Walkway, bool Floor) _ghostStand;
    /// <summary>
    /// How far the ghost may still sink and rise at its last place (PlacementCheck.Margins, after the nudge); the height keys stop at them.
    /// </summary>
    PlacementCheck.VerticalMargins _ghostMargins = PlacementCheck.VerticalMargins.Unlimited;

    /// <summary>
    /// Step before rounding the ghost, which can move it across a camera distance threshold.
    /// </summary>
    internal float GhostGridStep { get; private set; }

    /// <summary>
    /// The ghost now: where the cursor meets the ground or a building's floor (On), its rotation (tilt included), the first failure.
    /// </summary>
    internal (Vector3 Position, Quaternion Rotation, PlacementFailure Failure, BuildingBuildData Building, Vector2[]? Hull, GhostFloor? On,
        string? Refusal, int Floor, bool OffTerrain, Func<string, bool>? PassThrough)? Ghost;
    /// <summary>
    /// The build map's keys held down (the ghost's controls run while held).
    /// </summary>
    readonly HashSet<Key> _buildHeld = [];
    /// <summary>
    /// The build map's actions, in the order a key bound to several is looked up.
    /// </summary>
    static readonly InputAction[] BuildActions = [.. Enum.GetValues<InputAction>().Where(InputBindings.IsBuildMap)];
    /// <summary>
    /// The timestamp of the last ghost update (<see cref="System.Diagnostics.Stopwatch"/>); 0 to start the frame time afresh.
    /// </summary>
    long _buildClock;
    /// <summary>
    /// Whether the queue's ghosts were drawn last frame, so an emptied queue clears them once.
    /// </summary>
    bool _ghostsDrawn;
    /// <summary>
    /// The placement failure shown in the message panel; null while the ghost can stand.
    /// </summary>
    string? _buildMessage;
    /// <summary>
    /// The wall line being laid (docs/game/buildings-production.md "Walls"): its wall, start, the snap there and whether it runs backwards; null
    /// outside a line.
    /// </summary>
    internal (BuildingBuildData Master, Vector3 Start, WallSnap? StartSnap, bool Reversed)? WallLine;
    /// <summary>
    /// The wall line's pieces this frame, each with its own placement check and footprint.
    /// </summary>
    internal readonly List<(WallPiece Piece, PlacementFailure Failure, Vector2[]? Hull, string? Refusal)> WallPieces = [];
    /// <summary>
    /// The snap at the wall line's end, and the snap of the ghost before the first click.
    /// </summary>
    WallSnap? _wallEndSnap, _ghostSnap;
    /// <summary>
    /// The wall line's end this frame: the snapped point, else the cursor's.
    /// </summary>
    Vector3 _wallEnd;
    /// <summary>
    /// The host building of the <c>is node</c> snap point the current ghost snapped onto; null when not snapped to a building's node.
    /// </summary>
    SnapHost? _ghostSnappedOn;

    /// <summary>
    /// The snap socket the ghost joined this frame and the one it held the frame before (<see cref="SocketSnap"/>); null for none.
    /// </summary>
    Vector3? _ghostSocket, _heldSocket;
    /// <summary>
    /// The world epoch and <see cref="WorldSnapshot.BuildingsRevision"/> for which <see cref="_levelSiteIds"/> was built.
    /// </summary>
    (long Epoch, long Built) _levelSitesAt = (-1, -1);
    /// <summary>
    /// Cached ids of standing sites in the current snapshot, so <see cref="StillLevel"/> does not allocate a set each frame.
    /// </summary>
    readonly HashSet<string> _levelSiteIds = new(StringComparer.Ordinal);
    /// <summary>
    /// Scratch list for blue snap node marker positions collected each frame while holding a node-snapping ghost.
    /// </summary>
    readonly List<Vector3> _blueNodes = [];
    /// <summary>
    /// This frame's facing arrows on the wall ghosts, handed to <see cref="PlayerInterface.Markers"/> with the ghosts.
    /// </summary>
    readonly List<MarkerRenderer.GhostArrow> _facingArrows = [];
    /// <summary>
    /// Scratch list of matching <c>is node</c> snap targets collected once per frame for both ghost snapping and blue node markers.
    /// </summary>
    readonly List<SnapTarget> _nodeTargets = [];
    /// <summary>
    /// Scratch set of site ids seen while collecting <see cref="_nodeTargets"/>, reused across frames.
    /// </summary>
    readonly HashSet<string> _snapHostSeen = new(StringComparer.Ordinal);
    /// <summary>
    /// Whether blue snap nodes were handed to the marker renderer last frame, so leaving clears them once.
    /// </summary>
    bool _blueNodesDrawn;
    /// <summary>
    /// The usage node markers of the ghosts (the queued ghosts' judged once per change of the queue).
    /// </summary>
    readonly UseNodeMarkers _useNodeMarkers = new();
    /// <summary>
    /// The buildable buildings by record id, made on first use.
    /// </summary>
    Dictionary<string, BuildingBuildData>? _buildIndex;

    /// <summary>
    /// The widgets the HUD gives way to while the build window is open (it covers the same lower edge of the screen).
    /// </summary>
    internal static readonly string[] BuildHiddenHud =
    [
        "InformationPanel", "MedicalPanel", "SquadPanel", "OrdersPanel", "FloorPanel", "ShortcutsPanel", "SpeedButtonsPanel", "TimeMoneyPanel",
        "BuildPanel",
    ];

    /// <summary>
    /// How far round the cursor the level's walls are read for a snap: the snap radius times sqrt 2, plus the longest wall (so the joins at the ends
    /// in reach are counted).
    /// </summary>
    const float LevelWallReach = 300;
    /// <summary>
    /// How far round the camera/cursor matching blue snap nodes are drawn while holding a node-snapping building.
    /// </summary>
    const float BlueNodeDrawReach = 800;
    /// <summary>
    /// The <c>node type</c> of <c>Node Turret</c>, the snap node a building with a <c>gun turret</c> snaps to (<b>Verified</b>, <c>0x1404dd250</c>).
    /// </summary>
    const int TurretNodeType = 3;
    /// <summary>
    /// The turn a turret takes on a snap node about its own up, after the node's: 270 degrees, which faces it off the wall (<b>Verified</b>:
    /// the node search <c>0x1404dda21</c> yaws a <c>gun turret</c> ghost 180 through <c>0x1404d4f80</c>, then the snapping ghost's position
    /// update <c>0x1404dde0b</c> yaws it a further 90; every base-game level turret on a <c>Node Turret</c> stands at its node's turn - 90).
    /// </summary>
    const float TurretNodeTurn = 1.5f * MathF.PI;

    #endregion

    #region Mode

    /// <summary>
    /// What build mode needs from the host (null: no build mode, B does nothing).
    /// </summary>
    public BuildServices? BuildHost { get => Services; set => Services = value; }

    /// <summary>
    /// Whether build mode is open.
    /// </summary>
    public bool BuildModeOn => Active;

    /// <summary>
    /// Whether the build mode Roads button shows the world roads overlay while build mode is open (leaving build mode hides them without
    /// changing <see cref="PlayerInterface.ShowWorldRoads"/>).
    /// </summary>
    public bool ShowRoads { get; set; }

    /// <summary>
    /// The buildings the player may build: every building while the level editor builds, otherwise the snapshot's unlocked ones.
    /// </summary>
    internal IReadOnlySet<string> Unlocked() =>
        player.LevelEditorPanel.LevelBuild ? player.LevelEditorPanel.LevelEveryBuilding() : player.Session.CurrentSnapshot.UnlockedBuildings;

    /// <summary>
    /// B: opens build mode (pausing the game and closing the inventory windows), or closes it (the queue of unconfirmed ghosts is dropped).
    /// </summary>
    public void ToggleBuildMode() => SetBuildMode(!Active);

    /// <summary>
    /// Opens build mode (pausing a running game and clearing the ghost) or closes it (dropping the queue and resuming the speed it paused); does not
    /// open without services or over a modal screen.
    /// </summary>
    internal void SetBuildMode(bool on)
    {
        if (on && (Services is null || player.FaithfulScreens.HasModal)) return;
        if (on == Active) return;
        Active = on;
        _buildHeld.Clear();
        Ghost = null;
        _ghostSnappedOn = null;
        _ghostSocket = _heldSocket = null;
        _buildMessage = null;
        _buildClock = 0;
        WallLine = null;
        WallPieces.Clear();
        _placeDrag = null;
        Gizmo.Reset();
        if (on)
        {
            BuildQueue.Clear();
            _undoStack.Clear();
            _redoStack.Clear();
            _ghostYaw = _ghostLift = 0;
            _ghostMargins = PlacementCheck.VerticalMargins.Unlimited;
            _ghostTilt = DefaultTilt;
            _buildCategory = null;
            _buildGroup = 0;
            BuildMember = null;
            BuildDiscarded = false;
            CloseOpenWindows();
            player.FaithfulScreens.Open("build");

            // The original recreates the window on entry (FUN_1404e65e0); retained list selections must not override the fresh menu bindings.
            FollowChoiceInLists(category: true);
            player.ContextMenuWindow.CloseContextMenu();
            // a player pause: the speed buttons and the pause key resume it
            if (player.Session.PausesForWindows && player.Session.Simulation.Speed != 0)
            {
                player.Session.RequestPause();
                _buildPausedGame = true;
            }
        }
        else
        {
            BuildQueue.Clear();
            _undoStack.Clear();
            _redoStack.Clear();
            player.FaithfulScreens.Close("build");
            ClearBlueNodes();
            ShowGhosts();
            // Confirm, Esc and the window's close all clear the request (FUN_1404d1870 -> FUN_140787d40(0)); a game that was paused before stays
            // paused.
            if (_buildPausedGame && player.Session.Simulation.Speed == 0) player.Session.RequestTogglePause();
            _buildPausedGame = false;

            // ... and recalculate the level of the player's town nearest the camera's focus (FUN_1404d1870).
            player.Say(new BuildModeClosed { Tick = player.Session.CommandTick });
        }
    }

    /// <summary>
    /// Closes non-modal gameplay windows on entering build mode (<c>FUN_1404e65e0</c> -> <c>FUN_1406e64f0</c>, <c>ForgottenGUI::closeAllWindows</c>:
    /// every inventory window, stats, tutorials, overview and prospecting, plus Meitou's exchange and shop sign picker).
    /// </summary>
    void CloseOpenWindows()
    {
        player.FaithfulScreens.Close("trader");
        player.InventoryWindows.CloseInventoryWindows();
        if (player.Exchange.IsOpen) player.Exchange.CloseWindow();
        if (player.ShopSignPicker.IsOpen) player.ShopSignPicker.Close();
        foreach (string screen in new[] { "overview", "stats", "prospect", "tutorials" }) player.FaithfulScreens.Close(screen);
    }

    #endregion

    #region Menu

    /// <summary>
    /// Drops the row the screen keeps highlighted in the buildings list (and the categories list with <paramref name="category"/>) after the code
    /// changed the choice, so the highlight follows the chosen category and group again; a kept row outlives the window (#670).
    /// </summary>
    void FollowChoiceInLists(bool category)
    {
        if (category) player.FaithfulScreens.ClearSelection("build", "CategoriesList");
        player.FaithfulScreens.ClearSelection("build", "BuildingsList");
    }

    /// <summary>
    /// Cache key for the filtered build menu categories and per-category groups so repeated per-frame queries do not re-filter the whole catalog
    /// while the menu, unlocked set, search filter, and shown-text revision are unchanged (#2268).
    /// </summary>
    readonly record struct MenuCacheKey(BuildMenu Menu, IReadOnlySet<string> Unlocked, int UnlockedCount, BuildMenuSearch Filter, bool LevelBuild,
        int TextRevision);

    MenuCacheKey? _menuCacheKey;
    IReadOnlyList<string>? _cachedCategories;
    readonly Dictionary<string, IReadOnlyList<BuildGroup>> _cachedShownGroups = new(StringComparer.Ordinal);

    /// <summary>
    /// Ensures the build menu cache matches the current menu, unlocked set, search filter, and shown-text revision, clearing stale entries when any
    /// change.
    /// </summary>
    bool EnsureMenuCache(out BuildMenu menu, out IReadOnlySet<string> unlocked)
    {
        if (Services is not { } host)
        {
            menu = null!;
            unlocked = null!;
            return false;
        }

        menu = host.Menu;
        unlocked = Unlocked();
        var key = new MenuCacheKey(menu, unlocked, unlocked.Count, Search.Filter, player.LevelEditorPanel.LevelBuild, ShownText.Revision);
        if (_menuCacheKey != key)
        {
            _menuCacheKey = key;
            _cachedCategories = null;
            _cachedShownGroups.Clear();
        }

        return true;
    }

    /// <summary>
    /// The menu's categories with something unlocked (sorted by name while the level editor builds) that the search keeps.
    /// </summary>
    internal IReadOnlyList<string> BuildCategories()
    {
        if (!EnsureMenuCache(out var menu, out var unlocked)) return [];
        if (_cachedCategories is not null) return _cachedCategories;

        var categories = menu.Categories(unlocked);
        if (player.LevelEditorPanel.LevelBuild) categories = [.. categories.Order(StringComparer.Ordinal)];
        return _cachedCategories = Search.Filter.Categories(categories, ShownCategory, c => menu.Groups(c, unlocked), ShownGroup, ShownMember);
    }

    /// <summary>
    /// Category <paramref name="category"/>'s groups that the search keeps, matching members first (<see cref="BuildMenuSearch.Groups"/>).
    /// </summary>
    IReadOnlyList<BuildGroup> ShownGroups(string category)
    {
        if (!EnsureMenuCache(out var menu, out var unlocked)) return [];
        if (_cachedShownGroups.TryGetValue(category, out var cached)) return cached;

        var groups = Search.Filter.Groups(menu.Groups(category, unlocked), Search.Filter.CategoryHit(ShownCategory(category)), ShownGroup,
            ShownMember);
        _cachedShownGroups[category] = groups;
        return groups;
    }

    /// <summary>
    /// The chosen category, or none until one is chosen or when it is no longer unlocked.
    /// </summary>
    internal string? CurrentCategory()
    {
        var categories = BuildCategories();
        return _buildCategory is { } chosen && categories.Contains(chosen) ? chosen : null;
    }

    /// <summary>
    /// The chosen category's groups with something unlocked that the search keeps.
    /// </summary>
    internal IReadOnlyList<BuildGroup> BuildGroups() => CurrentCategory() is { } category ? ShownGroups(category) : [];

    /// <summary>
    /// The chosen group; null without groups or after a right click dropped the held building.
    /// </summary>
    internal BuildGroup? CurrentGroup()
    {
        var groups = BuildGroups();
        return groups.Count == 0 || BuildDiscarded ? null : groups[Math.Clamp(_buildGroup, 0, groups.Count - 1)];
    }

    /// <summary>
    /// The building the ghost shows: the chosen member of the chosen group (its default pick otherwise).
    /// </summary>
    internal BuildingBuildData? CurrentBuilding() =>
        CurrentGroup() is { } group ? BuildMember is { } member && group.Members.Contains(member) ? member : group.Default : null;

    /// <summary>
    /// The window's buildings for the mods (<see cref="Modding.ModInterface.BuildEntries"/>): each listed category, its groups, each group's members;
    /// none while build mode is off.
    /// </summary>
    internal IReadOnlyList<Modding.UiBuildEntry> ModEntries()
    {
        if (!Active || Services is null) return [];

        var list = new List<Modding.UiBuildEntry>();
        foreach (var category in BuildCategories())
        {
            var groups = ShownGroups(category);
            for (int g = 0; g < groups.Count; g++)
            {
                foreach (var member in groups[g].Members) list.Add(new(member.Id, member.Name, category, groups[g].Name, g));
            }
        }

        return list;
    }

    /// <summary>
    /// The chosen building's id for the mods; null without one or while build mode is off.
    /// </summary>
    internal string? ModChoice => Active ? CurrentBuilding()?.Id : null;

    /// <summary>
    /// Chooses a listed building for a mod as clicks on its category, its group and its variant do; false while build mode is off or when the window
    /// does not list it.
    /// </summary>
    internal bool ModChoose(string building)
    {
        // A building the search hides is shown again by emptying the query.
        if (Active && Search.Filter.Active && ModEntries().All(e => e.Building != building)) Search.Clear();
        if (ModEntries().FirstOrDefault(e => e.Building == building) is not { } entry) return false;
        if (ShownGroups(entry.Category)[entry.GroupIndex].Members.FirstOrDefault(m => m.Id == building) is not { } member) return false;

        _buildCategory = entry.Category;
        BuildDiscarded = false;
        _buildGroup = entry.GroupIndex;
        BuildMember = member;
        _ghostSocket = _heldSocket = null;
        FollowChoiceInLists(category: true);
        return true;
    }

    /// <summary>
    /// Steps the chosen group's member by <paramref name="step"/> (wrapping round), resetting the lift.
    /// </summary>
    internal void StepVariant(int step)
    {
        if (CurrentGroup() is not { Members.Count: > 1 } group || CurrentBuilding() is not { } current) return;
        int count = group.Members.Count;
        int index = ((group.Members.ToList().IndexOf(current) + step) % count + count) % count;
        BuildMember = group.Members[index];
        _ghostLift = 0;
        _ghostSocket = _heldSocket = null;
    }

    /// <summary>
    /// Selects a category from the native Meitou build window, dropping any gizmo selection and showing the category's buildings.
    /// </summary>
    internal void SelectCategory(string category)
    {
        _buildCategory = category;
        BuildDiscarded = false;
        _buildGroup = 0;
        BuildMember = null;
        _ghostLift = 0;
        _ghostSocket = _heldSocket = null;
        Gizmo.ClearSelection();
        FollowChoiceInLists(category: false);
    }

    /// <summary>
    /// Selects a building group from the native Meitou build window (in level-editor mode, clicking the active group drops the choice).
    /// </summary>
    internal void SelectGroup(int groupIndex)
    {
        if (player.LevelEditorPanel.LevelBuild && !BuildDiscarded && groupIndex == _buildGroup)
        {
            player.LevelEditorPanel.DropPlacementChoice();
            return;
        }

        _buildGroup = groupIndex;
        BuildDiscarded = false;
        BuildMember = null;
        _ghostLift = 0;
        _ghostSocket = _heldSocket = null;
        Gizmo.ClearSelection();
    }

    /// <summary>
    /// Updates the native Meitou search query and reconciles the chosen category and group against the filtered results.
    /// </summary>
    internal void SetNativeSearchQuery(string query)
    {
        string? groupName = CurrentGroup()?.Name;
        if (!Search.SetNativeQuery(query)) return;

        var categories = BuildCategories();
        if (_buildCategory is not null && !categories.Contains(_buildCategory))
            _buildCategory = categories.Count > 0 ? categories[0] : null;
        else if (_buildCategory is null && query.Length > 0 && categories.Count > 0)
            _buildCategory = categories[0];

        var groups = BuildGroups();
        int keep = groupName is null ? -1 : groups.ToList().FindIndex(g => g.Name == groupName);
        _buildGroup = keep >= 0 ? keep : 0;
        BuildMember = null;
        _ghostLift = 0;
    }

    /// <summary>
    /// The current placement error message (from the active ghost, wall line, or gizmo drag), or null when placement is valid.
    /// </summary>
    internal string? BuildMessage => _buildMessage;

    /// <summary>
    /// The active decay warning for the held ghost when placed standalone outside any building or outpost on a server, or null.
    /// </summary>
    internal string? DecayWarning => Ghost is { } g ? SiteExpiry.GhostWarning(player, g.Building, g.Position, GhostParent) : null;

    /// <summary>
    /// The index of the selected group within <see cref="BuildGroups"/>, or -1 when discarded or empty.
    /// </summary>
    internal int CurrentGroupIndex => CurrentGroup() is null ? -1 : Math.Clamp(_buildGroup, 0, Math.Max(0, BuildGroups().Count - 1));

    /// <summary>
    /// Looks up build metadata for <paramref name="recordId"/> from <see cref="BuildServices.Menu"/>.
    /// </summary>
    internal BuildingBuildData? DataOf(string recordId)
    {
        if (Services is not { } host) return null;
        _buildIndex ??= host.Menu.Catalog.GroupBy(b => b.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return _buildIndex.GetValueOrDefault(recordId);
    }

    /// <summary>
    /// The bounds extent of <paramref name="building"/> in its local space.
    /// </summary>
    internal Vector3 BoundsSizeOf(BuildingBuildData building) => GhostBoundsSize(building);

    /// <summary>
    /// The queued ghost <paramref name="ray"/> meets nearest the camera (its footprint, or a column round its mesh bounds), or -1 when none is hit.
    /// The original tests each ghost's mesh triangles and takes the first in the queue (<c>FUN_140774550</c>); Meitou's column is wider than a
    /// small piece such as a torch, so it can be clicked, and the nearest wins so a large ghost behind it does not take the click.
    /// </summary>
    internal int FindQueuedUnderRay((Vector3 Origin, Vector3 Direction) ray)
    {
        int best = -1;
        float bestT = float.MaxValue;
        for (int i = 0; i < BuildQueue.Count; i++)
        {
            if (QueuedRayT(BuildQueue[i], ray) is not { } t || t >= bestT) continue;
            best = i;
            bestT = t;
        }

        return best;
    }

    /// <summary>
    /// The distance along <paramref name="ray"/> at which it meets a queued ghost: its footprint at the height it stands, else a vertical column
    /// round its scaled mesh bounds, at least 6 units (and a fixed share of the camera distance) wide and 8 tall; null when it misses both.
    /// </summary>
    float? QueuedRayT(QueuedGhost ghost, (Vector3 Origin, Vector3 Direction) ray)
    {
        if (FootprintRayT(ghost, ray) is { } t) return t;
        if (Services is not { } host) return null;

        float scale = ghost.Building.Scale;
        var (min, max) = MeshBounds(host, ghost.Building.Id) is { } box
            ? (box.Min * scale, box.Max * scale)
            : default;
        var axis = ghost.Position + Vector3.Transform(GhostCentre(host, ghost.Building), ghost.Rotation);
        float low = MathF.Min(min.Y, 0f);
        float high = MathF.Max(max.Y, low + 8f);
        float least = MathF.Max(6f, Vector3.Distance(player.Eye, axis) * 0.012f);
        float reach = MathF.Max(least, MathF.Max(max.X - min.X, max.Z - min.Z) * 0.55f);
        var bottom = axis with { Y = ghost.Position.Y + low };
        var top = axis with { Y = ghost.Position.Y + high };
        return WorldPicking.RaySegment(ray.Origin, ray.Direction, bottom, top, reach);
    }

    /// <summary>
    /// Updates a queued ghost's transform and recomputes its footprint hull and collision boxes in place.
    /// </summary>
    internal void ReplaceQueuedTransform(int index, Vector3 position, Quaternion rotation, GhostFloor? floor, Vector2[]? hull,
        bool? yAdjusted = null, float? surfaceOffset = null)
    {
        if (index < 0 || index >= BuildQueue.Count || Services is not { } host) return;

        var old = BuildQueue[index];
        var nextHull = hull ?? host.Placement.Footprint(old.Building.Id)?.Place(position,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, PlacementCheck.YawOf(rotation)));
        var nextBoxes = Boxes(old.Building, position, rotation);
        int nextFloor = floor?.Floor ?? old.Floor;
        string? nextParent = floor?.Parent ?? old.Parent;
        bool nextOutside = floor is not null ? floor.Outside : old.Outside;
        BuildQueue[index] = new QueuedGhost(old.Building, position, rotation, nextFloor, nextHull, nextParent, nextOutside)
        {
            Boxes = nextBoxes,
            GizmoOriginPosition = old.GizmoOriginPosition ?? old.Position,
            GizmoYAdjusted = yAdjusted ?? old.GizmoYAdjusted,
            GizmoSurfaceOffset = old.GizmoSurfaceOffset ?? surfaceOffset,
        };
    }

    /// <summary>
    /// Evaluates placement validity for a gizmo-dragged queued ghost or placed furniture piece, excluding itself from overlap checks;
    /// <paramref name="joined"/> is the already-evaluated joint it stands at, when <see cref="GizmoSocket"/> put it there.
    /// </summary>
    internal (PlacementFailure Failure, string? Refusal, GhostFloor? Floor, Vector2[]? Hull) JudgeGizmoPosition(
        BuildingBuildData building, Vector3 position, Quaternion rotation, string? currentParent, int currentFloor,
        string? ignoreSiteId, int ignoreQueueIndex, SocketSnap.SnapResult? joined = null)
    {
        if (Services is not { } host) return (PlacementFailure.None, null, null, null);

        PlacementQuery query;
        PlacementFailure failure;
        string? refusal;
        if (joined is { } snap)
        {
            (query, failure, refusal) = (snap.Query, player.LevelEditorPanel.LevelBuild ? PlacementFailure.None : snap.Failure, snap.Refusal);
        }
        else
        {
            query = AtJoints(GizmoQuery(host, building, position, rotation, currentParent, currentFloor, ignoreSiteId, ignoreQueueIndex));
            refusal = null;
            failure = player.LevelEditorPanel.LevelBuild ? PlacementFailure.None : PlacementCheck.Evaluate(query, out refusal);
        }

        var hull = host.Placement.Footprint(building.Id)?.Place(query.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, query.Yaw));
        return (failure, refusal, query.On, hull);
    }

    /// <summary>
    /// A piece the gizmo moved to <paramref name="position"/> at the joint where one of its own ends meets another building's snap socket
    /// (<see cref="SocketSnap"/>); null out of reach.
    /// </summary>
    internal SocketSnap.SnapResult? GizmoSocket(
        BuildingBuildData building, Vector3 position, Quaternion rotation, string? currentParent, int currentFloor,
        string? ignoreSiteId, int ignoreQueueIndex)
    {
        if (!JoinsSockets(building) || Services is not { } host) return null;

        var query = GizmoQuery(host, building, position, rotation, currentParent, currentFloor, ignoreSiteId, ignoreQueueIndex);
        return SocketSnap.Find(query, SocketHosts(query), SnapContextFor(host, query.On?.Parent, ignoreSiteId));
    }

    /// <summary>
    /// What a piece the gizmo moves is judged by at <paramref name="position"/>, itself left out of the sites and the queue.
    /// </summary>
    PlacementQuery GizmoQuery(BuildServices host, BuildingBuildData building, Vector3 position, Quaternion rotation, string? currentParent,
        int currentFloor, string? ignoreSiteId, int ignoreQueueIndex)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var otherQueue = ignoreQueueIndex >= 0
            ? BuildQueue.Where((_, i) => i != ignoreQueueIndex).ToList()
            : BuildQueue;
        var otherSites = ignoreSiteId is not null
            ? snapshot.Buildings.Where(b => !string.Equals(b.Id, ignoreSiteId, StringComparison.Ordinal)).ToList()
            : snapshot.Buildings;

        var on = GizmoFloor(host, building, currentParent, position, ignoreSiteId);
        return new PlacementQuery(building, position, rotation, PlacementCheck.YawOf(rotation), on?.Floor ?? currentFloor,
            host.PartsAt(building.Id, position), otherQueue, snapshot.Characters, otherSites, host.Towns(), host.PlayerFactionId(), host.Placement)
        {
            On = on,
            Carrier = FloorUnder(snapshot, position, player.Picking.CarrierHidden),
        };
    }

    #endregion

    #region Keys

    /// <summary>
    /// Whether build mode has an active wall line, queued ghost, or recorded edit that can be undone.
    /// </summary>
    internal bool CanUndo => WallLine is not null || _undoStack.Count > 0 || BuildQueue.Count > 0;

    /// <summary>
    /// Whether build mode has an undone edit that can be redone.
    /// </summary>
    internal bool CanRedo => _redoStack.Count > 0;

    /// <summary>
    /// Where the ray down to the floor of a placed piece starts above it, and how long it is (units). A ceiling piece hangs just below its ceiling
    /// with the whole room under it: its ray starts at the piece itself, as above it lies the floor of the next level.
    /// </summary>
    internal static (float Above, float Reach) FloorProbe(BuildingBuildData building) =>
        building.CeilingPlacement ? (0, FurnitureFloorReach) : (8, 24);

    /// <summary>
    /// The building floor a gizmo-dragged item at <paramref name="position"/> stands on, or hangs over from the ceiling: probed downward
    /// (<see cref="FloorProbe"/>), only for furniture or an already-parented item (a standalone building stays unparented), and never the dragged
    /// site itself.
    /// </summary>
    static GhostFloor? GizmoFloor(BuildServices host, BuildingBuildData building, string? currentParent, Vector3 position, string? ignoreSiteId)
    {
        if (!BuildGizmo.IsFurnitureRecord(building, currentParent)) return null;

        var (above, reach) = FloorProbe(building);
        var hit = host.Placement.FloorAlong(position with { Y = position.Y + above }, -Vector3.UnitY, reach)?.Floor;
        return hit is not null && !string.Equals(hit.Parent, ignoreSiteId, StringComparison.Ordinal) ? hit : null;
    }

    /// <summary>
    /// Records an edit on the undo stack and clears the redo stack.
    /// </summary>
    void RecordEdit(BuildEdit edit)
    {
        _undoStack.Add(edit);
        _redoStack.Clear();
    }

    /// <summary>
    /// Records the removal of a queued ghost at <paramref name="index"/> so <c>Ctrl+Z</c> / <c>Ctrl+Y</c> can restore and remove it.
    /// </summary>
    internal void RecordQueueRemove(int index, QueuedGhost ghost) => RecordEdit(new QueueRemoveEdit(index, ghost));

    /// <summary>
    /// Records a gizmo move on a queued ghost at <paramref name="index"/> for Undo / Redo.
    /// </summary>
    internal void RecordQueueMove(int index, QueuedGhost before, QueuedGhost after) => RecordEdit(new QueueMoveEdit(index, before, after));

    /// <summary>
    /// Records a gizmo relocation of an already-placed player building or furniture piece for Undo / Redo.
    /// </summary>
    internal void RecordSiteMove(string siteId, Vector3 beforePos, Quaternion beforeRot, int beforeFloor, string? beforeParent, bool beforeOutside,
        Vector3 afterPos, Quaternion afterRot, int afterFloor, string? afterParent, bool afterOutside) =>
        RecordEdit(new SiteMoveEdit(siteId, beforePos, beforeRot, beforeFloor, beforeParent, beforeOutside,
            afterPos, afterRot, afterFloor, afterParent, afterOutside));

    /// <summary>
    /// Records a gizmo relocation of a session-placed level-editor building for Undo / Redo, updating any earlier history entries if the move
    /// crossed a zone boundary and changed the placement key.
    /// </summary>
    internal void RecordLevelMove(string previousKey, string nextKey, Vector3 beforePos, Quaternion beforeRot, Vector3 afterPos, Quaternion afterRot)
    {
        if (!string.Equals(previousKey, nextKey, StringComparison.Ordinal)) RemapLevelMoveKeys(previousKey, nextKey);
        RecordEdit(new LevelMoveEdit(nextKey, beforePos, beforeRot, afterPos, afterRot));
    }

    /// <summary>
    /// Updates every <see cref="LevelMoveEdit"/> in the undo and redo stacks whose key matched <paramref name="oldKey"/> to
    /// <paramref name="newKey"/> after a cross-zone move.
    /// </summary>
    void RemapLevelMoveKeys(string oldKey, string newKey)
    {
        foreach (var le in _undoStack.Concat(_redoStack).OfType<LevelMoveEdit>())
        {
            if (string.Equals(le.Key, oldKey, StringComparison.Ordinal)) le.Key = newKey;
        }
    }

    /// <summary>
    /// Handles build-mode keyboard shortcuts (<c>Ctrl+Z</c> undo, <c>Ctrl+Y</c> and <c>Ctrl+Shift+Z</c> redo); returns true when taken.
    /// </summary>
    internal bool BuildShortcutKey(Key key, bool ctrl, bool shift)
    {
        if (!Active || !ctrl) return false;
        if (key == Key.Z && !shift)
        {
            BuildUndo();
            return true;
        }

        if (key == Key.Y || (key == Key.Z && shift))
        {
            BuildRedo();
            return true;
        }

        return false;
    }

    /// <summary>
    /// A key press while build mode is on: the build map (docs/game/ui-input.md section 4, checked first in build mode) takes the keys bound to its
    /// actions (<see cref="InputBindings.IsBuildMap"/>; default <c>,</c> <c>.</c> rotate, <c>-</c> <c>=</c> move down / up, <c>[</c> <c>]</c> and
    /// NUM- / NUM+ tilt, Backspace undo and Space apply). Returns true when the key was taken, so the host does not also pause or turn the camera.
    /// </summary>
    public bool BuildKey(Key key, bool shift)
    {
        player.UiInput++;
        if (BuildAction(key) is not { } action) return false;
        if (!Active)
        {
            // The level editor's Items tool turns what it holds with the same keys.
            if (!player.LevelEditorPanel.Records.Turns || action is not (InputAction.BuildRotateLeft or InputAction.BuildRotateRight)) return false;

            _buildHeld.Add(key);
            return true;
        }

        if (action == InputAction.BuildUndo) BuildUndo();
        else if (action == InputAction.BuildApply) QueueGhost();
        else _buildHeld.Add(key);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="key"/> is a build map key that the cinema's numpad must not take (NUM+ / NUM- by default, while building).
    /// </summary>
    public bool OwnsBuildNumpad(Key key) => Active && BuildAction(key) is not null;

    /// <summary>
    /// The build map action <paramref name="key"/> is bound to (matching chords first), or null.
    /// </summary>
    InputAction? BuildAction(Key key)
    {
        var held = player.HeldModifiers;
        foreach (var action in BuildActions)
            if (player.Session.Bindings.Matches(action, key, held)) return action;
        return null;
    }

    /// <summary>
    /// Whether a key bound to <paramref name="action"/> is held (checking modifiers for chord bindings).
    /// </summary>
    internal bool BuildHeld(InputAction action)
    {
        var held = player.HeldModifiers;
        return _buildHeld.Any(k => player.Session.Bindings.Matches(action, k, held));
    }

    /// <summary>
    /// A key went up: the build map's controls stop.
    /// </summary>
    public void BuildKeyUp(Key key)
    {
        player.UiInput++;
        _buildHeld.Remove(key);
    }

    #endregion

    #region Update

    /// <summary>
    /// Once a frame: the held keys move the ghost at the documented speeds, the ghost follows the cursor, is judged and drawn.
    /// </summary>
    internal void UpdateBuild()
    {
        if (Active && !player.FaithfulScreens.IsOpen("build")) SetBuildMode(false);   // Esc closed the window
        player.LevelEditorPanel.UpdateLevelEditor();
        UpdateSite();
        UpdateStorageOpening();
        player.Furniture.UpdateRock();
        if (!Active || Services is not { } host)
        {
            if (_blueNodesDrawn) ClearBlueNodes();
            if (_ghostsDrawn || player.LevelEditorPanel.WantsGhost) ShowGhosts();
            return;
        }

        bool precision = UpdateControls();

        Ghost = null;
        _ghostMargins = PlacementCheck.VerticalMargins.Unlimited;
        WallPieces.Clear();
        _wallEndSnap = _ghostSnap = null;
        _ghostSnappedOn = null;
        (_heldSocket, _ghostSocket) = (_ghostSocket, null);
        if (WallLine is { } line && line.Master != CurrentBuilding()) WallLine = null;

        UpdateBlueNodes(host);

        if (!Gizmo.Dragging)
        {
            if (_placeDrag is { } drag)
            {
                if (WallLine is not null || CurrentBuilding() != drag.Building)
                {
                    _placeDrag = null;
                }
                else
                {
                    UpdatePlaceDragYaw(drag, precision);
                    PlaceGhost(host, drag.Building, drag.Ray, drag.TerrainHit);
                }
            }
            else if (WallLine is { } active && !player.PointerPanel.PointerOverUi && player.Ray(player.Mouse) is { } lineRay
                && player.Picking.GroundHit(lineRay.Origin, lineRay.Direction) is { } lineEnd)
            {
                LayWall(host, active, lineEnd);
            }
            else if (WallLine is null && CurrentBuilding() is { } building && !player.PointerPanel.PointerOverUi && player.Ray(player.Mouse) is { } ray
                && player.Picking.GroundHit(ray.Origin, ray.Direction) is { } terrainHit)
            {
                PlaceGhost(host, building, ray, terrainHit);
            }
        }

        _buildMessage = Gizmo.Dragging && Gizmo.DragFailure != PlacementFailure.None
            ? PlacementCheck.Message(Gizmo.DragFailure, Gizmo.DragRefusal)
            : Ghost is { Failure: not PlacementFailure.None } g ? PlacementCheck.Message(g.Failure, g.Refusal)
            : WallPieces.FirstOrDefault(p => p.Failure != PlacementFailure.None) is { Piece.Data: not null } bad
                ? PlacementCheck.Message(bad.Failure, bad.Refusal) : null;
        ShowGhosts();
    }

    /// <summary>
    /// The held build keys turn, raise and tilt the ghost at their documented speeds, then update the gizmo; returns whether precision is active.
    /// </summary>
    bool UpdateControls()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = _buildClock == 0 ? 0 : (float)Math.Min(System.Diagnostics.Stopwatch.GetElapsedTime(_buildClock, now).TotalSeconds, 0.1);
        _buildClock = now;
        float Held(InputAction plus, InputAction minus) => (BuildHeld(plus) ? 1f : 0f) - (BuildHeld(minus) ? 1f : 0f);
        float rotateKeys = Held(InputAction.BuildRotateRight, InputAction.BuildRotateLeft);
        bool precision = player.NativeMeitouHud && Gizmo.IsPrecision(player.SlowModifier);
        float speedScale = precision ? BuildGizmo.PrecisionScale : 1f;

        bool editingSelected = Gizmo.HasSelection && CurrentBuilding() is null;
        if (!editingSelected)
            _ghostYaw += rotateKeys * RotateDegreesPerSecond * speedScale * MathF.PI / 180 * dt;

        // The height keys (FUN_1404d5420): up goes by at most the up margin, and when it cannot (or is not held) down goes by at most the down
        // margin.
        float heightKeys = Held(InputAction.BuildMoveUp, InputAction.BuildMoveDown);
        float tiltKeys = Held(InputAction.BuildTiltIncrease, InputAction.BuildTiltDecrease);
        if (!editingSelected)
        {
            float lift = (player.SlowModifier ? SlowMove : MoveUnitsPerSecond * speedScale) * dt;
            if (BuildHeld(InputAction.BuildMoveUp) && _ghostMargins.Up > 0) MoveGhost(lift);
            else if (BuildHeld(InputAction.BuildMoveDown) && _ghostMargins.Down > 0) MoveGhost(-lift);
            if (MathF.Abs(_ghostLift) > MaxLift) _ghostLift = 0;

            _ghostTilt = Math.Clamp(_ghostTilt + tiltKeys * TiltPerSecond * speedScale * dt, 0, 1);
        }

        Gizmo.Update(this, dt, player.SlowModifier, player.PointerPanel.PointerOverUi,
            editingSelected ? rotateKeys : 0f,
            editingSelected ? heightKeys : 0f,
            editingSelected ? tiltKeys : 0f);
        return precision;
    }

    /// <summary>
    /// Moves the ghost within its remaining vertical margins, consuming them so several mouse events before a frame cannot pass the limit.
    /// </summary>
    void MoveGhost(float lift)
    {
        float step = Math.Clamp(lift, -MathF.Max(0, _ghostMargins.Down), MathF.Max(0, _ghostMargins.Up));
        _ghostLift += step;
        _ghostMargins = new(_ghostMargins.Down + step, _ghostMargins.Up - step);
    }

    /// <summary>
    /// The ghost of the chosen building under the cursor: on a building's floor when one is under the ray, else on a raised walkway (a wall top),
    /// else on the terrain, its bounds centre over the cursor (<see cref="GhostCentre"/>), tilted to the ground, settled and judged; a wall ghost
    /// snaps to its link points first, a <c>snaps to</c> ghost to its target, one with snap sockets to a building that takes them.
    /// </summary>
    void PlaceGhost(BuildServices host, BuildingBuildData building, (Vector3 Origin, Vector3 Direction) ray, Vector3 terrainHit)
    {
        var (hit, on, surface, stoodOn) = GhostStand(host, building, ray, terrainHit);

        // The lift that settled the ghost into the ground ends where it comes onto a floor or a walkway (FUN_1404d5420 zeroes the lift while the
        // cursor meets anything but the terrain): kept, it buried the ghost in a floor. The height keys still work there (engine choice).
        var stand = (Walkway: surface is not null, Floor: on is not null);
        if (stand != _ghostStand && stand != default) _ghostLift = 0;
        _ghostStand = stand;

        var origin = hit - Vector3.Transform(GhostCentre(host, building), Quaternion.CreateFromAxisAngle(Vector3.UnitY, _ghostYaw));
        var footprint = host.Placement.Footprint(building.Id);
        var box = footprint?.Bounds ?? (new Vector2(-4), new Vector2(4));
        bool level = surface is not null || PlacementCheck.SnappingGhost(building);

        // A ceiling light hangs CeilingHang below the ceiling over the floor point (its mesh hangs below its origin, so on the floor it was buried
        // under it).
        float y = building.CeilingPlacement && on?.Ceiling is { } ceiling ? ceiling - CeilingHang : hit.Y;
        var position = new Vector3(origin.X, y + _ghostLift, origin.Z);
        if (player.NativeMeitouHud && Gizmo.IsGridSnap)
        {
            GhostGridStep = Gizmo.GridStepFor(position, Gizmo.IsPrecision(player.SlowModifier));
            position = Gizmo.GridFor(on).Snap(position, GhostGridStep);
            if (on is null && surface is null && !building.CeilingPlacement)
                position = position with { Y = host.Placement.Ground(position.X, position.Z) + _ghostLift };
        }

        // On a building's floor, tilt to the floor's own normal (FUN_1404daa20 runs indoors too; #2406: furniture in a tilted house stood upright).
        var rotation = GhostTilt(host, building, level, on is not null ? on.Normal ?? Vector3.UnitY : null, new Vector2(position.X, position.Z), box);

        // On a raised walkway the walls under the ghost carry it (engine choice).
        var snapshot = player.Session.CurrentSnapshot;

        // On a carrier's open floor the ghost stands square to the floor, however the carrier leans (docs/modding.md "Carriers").
        rotation = FloorTurn(snapshot, position, _ghostYaw, player.Picking.CarrierHidden) ?? rotation;
        var query = new PlacementQuery(building, position, rotation, _ghostYaw, on?.Floor ?? 0, host.PartsAt(building.Id, position),
            BuildQueue, snapshot.Characters, snapshot.Buildings, host.Towns(), host.PlayerFactionId(), host.Placement)
        {
            On = on,
            Surface = surface,
            StoodOn = stoodOn,
            Carrier = FloorUnder(snapshot, position, player.Picking.CarrierHidden),
            Lift = _ghostLift,
            PassThrough = surface is null ? null : IsWall,
            // An unsnapped wall ghost outside a line passes queued connectors and wedges, not placed ones (Verified, FUN_1404283e0,
            // FUN_140428290); a snapped one passes every wall (SnapToWall).
            QueuedPassThrough = building.LinksTogether ? IsConnectorOrWedge : null,
        };
        SocketSnap.SnapResult? socketSnap = null;
        query = SnapToWall(query) ?? SnapToTarget(host, query, hit, ray) ?? SnapToSocket(host, query, hit, ray, out socketSnap) ?? Settled(query);
        if (socketSnap is null && query.Position != position) query = query with { Parts = host.PartsAt(building.Id, query.Position) };

        // A carrier's node: its floor.
        if (query.Snapped) query = query with { Carrier = FloorUnder(snapshot, query.Position, player.Picking.CarrierHidden) };
        _ghostSnappedOn = query.SnappedOn;

        string? refusal = null;
        PlacementFailure failure;
        if (player.LevelEditorPanel.LevelBuild)
        {
            failure = PlacementFailure.None;
        }
        else if (!Unlocked().Contains(building.Id))
        {
            failure = PlacementFailure.NotAvailable;
        }
        else if (socketSnap is { } judged)
        {
            (failure, refusal) = (judged.Failure, judged.Refusal);
        }
        else
        {
            failure = PlacementCheck.Evaluate(query, out refusal);
        }
        var hull = footprint?.Place(query.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, query.Yaw));
        bool offTerrain = query.Surface is not null || query.Carrier is not null;
        Ghost = (query.Position, query.Rotation, failure, building, hull, query.On, refusal, query.Floor, offTerrain, query.PassThrough);
    }

    /// <summary>
    /// How far above or below a floor's height a ghost counts as standing on it (units).
    /// </summary>
    const float FloorReach = 8;

    /// <summary>
    /// The carrier whose open floor <paramref name="at"/> stands on (docs/modding.md "Carriers"), or null; none without a mod's floors. A floor of
    /// a carrier in <paramref name="hidden"/> (cut away from view: the ghost passes through it) is skipped.
    /// </summary>
    internal static Simulation.Carriers.CarrierId? FloorUnder(WorldSnapshot snapshot, Vector3 at,
        Func<Simulation.Carriers.CarrierId, bool>? hidden = null) => OpenFloor(snapshot, at, hidden)?.Carrier;

    /// <summary>
    /// The open floor of a carrier <paramref name="at"/> stands on, as <see cref="FloorUnder"/> finds its carrier; null for none.
    /// </summary>
    static Simulation.Carriers.CarrierFloor? OpenFloor(WorldSnapshot snapshot, Vector3 at, Func<Simulation.Carriers.CarrierId, bool>? hidden)
    {
        foreach (var floor in snapshot.CarrierFloors)
            if (!floor.Closed && floor.Holds(at, FloorReach) && hidden?.Invoke(floor.Carrier) != true) return floor;

        return null;
    }

    /// <summary>
    /// The turn of a ghost of <paramref name="yaw"/> standing on a carrier's open floor at <paramref name="at"/>, square to the floor; null on
    /// no such floor.
    /// </summary>
    internal static Quaternion? FloorTurn(WorldSnapshot snapshot, Vector3 at, float yaw, Func<Simulation.Carriers.CarrierId, bool>? hidden = null) =>
        OpenFloor(snapshot, at, hidden) is { } floor ? OnFloor(floor, yaw) : null;

    /// <summary>
    /// A ghost's turn on a carrier's floor: its yaw, leant as the floor's up leans from the world's.
    /// </summary>
    static Quaternion OnFloor(Simulation.Carriers.CarrierFloor floor, float yaw)
    {
        var up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, floor.Rotation));
        var axis = Vector3.Cross(Vector3.UnitY, up);
        float sine = axis.Length();
        var lean = sine < 1e-5f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(axis / sine, MathF.Atan2(sine, up.Y));
        return Quaternion.Normalize(lean * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
    }

    /// <summary>
    /// Where the ghost stands under the cursor: a finished piece of furniture the ray meets before a building's floor (<see cref="FurnitureStand"/>),
    /// else that floor, else a raised walkable surface outside the rooms (a wall top, as a move order picks it), else the terrain. A wall stands on
    /// the terrain.
    /// </summary>
    (Vector3 Hit, GhostFloor? On, float? Surface, ObjectSurface? StoodOn) GhostStand(BuildServices host, BuildingBuildData building,
        (Vector3 Origin, Vector3 Direction) ray, Vector3 terrainHit)
    {
        if (building.LinksTogether) return (terrainHit, null, null, null);

        float length = Vector3.Distance(ray.Origin, terrainHit);
        float reach = player.Picking.FloorReach(ray.Origin, ray.Direction, terrainHit);
        if (host.Placement.FloorAlong(ray.Origin, ray.Direction, reach) is { } floor)
        {
            return FurnitureStand(host, ray, floor.Position) is { } furniture
                ? (furniture.Hit, furniture.On, null, furniture.Face)
                : (floor.Position, floor.Floor, null, null);
        }

        // Engine stand-in for the original's ghost meeting the physics shapes: walls have no rooms, so a turret over a wall top went to the terrain
        // inside the wall (#431).
        var top = player.Picking.SurfaceMoveHit?.Invoke(ray.Origin, ray.Direction, length);
        return top is { } walkway ? (walkway, null, walkway.Y, null) : (terrainHit, null, null, null);
    }

    /// <summary>
    /// The ghost on a finished piece of furniture (a site standing in a building) the ray meets before the floor at <paramref name="floorHit"/>: the
    /// original's cursor ray takes the furniture's collision groups and puts the ghost's bounds centre on the hit (docs/game/buildings-production.md
    /// "Ghost under the cursor"). It stands on the floor under the hit, judged by the face it met; null when the ray meets no furniture first or no
    /// floor lies under the hit.
    /// </summary>
    (Vector3 Hit, GhostFloor On, ObjectSurface Face)? FurnitureStand(BuildServices host, (Vector3 Origin, Vector3 Direction) ray, Vector3 floorHit)
    {
        float limit = Vector3.Distance(ray.Origin, floorHit);
        if (player.Picking.FurnitureHit(host, ray.Origin, ray.Direction, limit) is not { } furniture) return null;

        var hit = ray.Origin + ray.Direction * furniture.T;
        var probe = hit + Vector3.UnitY * FurnitureFloorProbe;
        if (host.Placement.FloorAlong(probe, -Vector3.UnitY, FurnitureFloorReach) is not { } under) return null;

        // The face either way round (the collision's winding is not known): the side the ray came from.
        var normal = Vector3.Dot(furniture.Normal, ray.Direction) > 0 ? -furniture.Normal : furniture.Normal;
        var up = Vector3.Transform(Vector3.UnitY, Quaternion.Normalize(furniture.Site.Rotation));

        return (hit, under.Floor, new ObjectSurface(normal, up));
    }

    /// <summary>
    /// The ghost's turn: <see cref="_ghostYaw"/>, tilted to <paramref name="floorNormal"/> on a building's floor or to the ground under its
    /// footprint box at <paramref name="at"/> (none when <paramref name="level"/>: on a walkway, or a snapping ghost,
    /// <see cref="PlacementCheck.SnappingGhost"/>), all the way for a building that matches the slope, else by the player's tilt factor, never more
    /// than its slope limit.
    /// </summary>
    Quaternion GhostTilt(BuildServices host, BuildingBuildData building, bool level, Vector3? floorNormal, Vector2 at, (Vector2 Min, Vector2 Max) box) =>
        Tilted(host, building, level, floorNormal, at, box, _ghostYaw, _ghostTilt);

    /// <summary>
    /// <see cref="GhostTilt"/> for a building turned by <paramref name="yaw"/> with the tilt factor <paramref name="factor"/>.
    /// </summary>
    static Quaternion Tilted(BuildServices host, BuildingBuildData building, bool level, Vector3? floorNormal, Vector2 at,
        (Vector2 Min, Vector2 Max) box, float yaw, float factor)
    {
        var normal = NormalUnder(host, level, floorNormal, at, box, yaw);
        float angle = MathF.Acos(Math.Clamp(normal.Y, -1, 1)) * (building.GhostMatchesSlope ? 1 : factor);
        if (building.MaxSlope > 0) angle = MathF.Min(angle, building.MaxSlope * MathF.PI / 180);

        var axis = Vector3.Cross(Vector3.UnitY, normal);
        var tilt = axis.LengthSquared() < 1e-10f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
        return tilt * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
    }

    /// <summary>
    /// The normal a ghost tilts to: that of the floor it stands on, else of the ground under its footprint box; straight up when level.
    /// </summary>
    static Vector3 NormalUnder(BuildServices host, bool level, Vector3? floorNormal, Vector2 at, (Vector2 Min, Vector2 Max) box, float yaw) =>
        level ? Vector3.UnitY : floorNormal ?? PlacementCheck.GroundNormal(host.Placement.Ground, at, yaw, box);

    /// <summary>
    /// The tilt factor the next held building takes (the slope keys and Ctrl with the mouse change it).
    /// </summary>
    internal float TiltFactor => _ghostTilt;

    /// <summary>
    /// The turn of a piece the gizmo moves, at <paramref name="position"/> with its own <paramref name="yaw"/> and tilt factor: tilted to the floor
    /// or ground under it, and level on a raised walkway, as a new ghost's (<see cref="GhostTilt"/>). Null for a piece whose turn does not come from
    /// the ground: a wall piece, a snapping ghost, one that joins snap sockets, and anything on a carrier.
    /// </summary>
    internal Quaternion? GizmoTilt(BuildingBuildData building, Vector3 position, float yaw, float factor, string? currentParent, string? ignoreSiteId) =>
        GizmoGround(building, position, currentParent, ignoreSiteId) is { } on
            ? Tilted(on.Host, building, on.Level, on.FloorNormal, new Vector2(position.X, position.Z), on.Box, yaw, factor)
            : null;

    /// <summary>
    /// How steep (radians) the floor or ground is that <see cref="GizmoTilt"/> tilts a piece to, whatever its slope limit; null where that is.
    /// </summary>
    internal float? GizmoSlope(BuildingBuildData building, Vector3 position, float yaw, string? currentParent, string? ignoreSiteId)
    {
        if (GizmoGround(building, position, currentParent, ignoreSiteId) is not { } on) return null;

        var normal = NormalUnder(on.Host, on.Level, on.FloorNormal, new Vector2(position.X, position.Z), on.Box, yaw);
        return MathF.Acos(Math.Clamp(normal.Y, -1, 1));
    }

    /// <summary>
    /// What a piece the gizmo moves stands on at <paramref name="position"/>; null for one whose turn does not come from it (<see cref="GizmoTilt"/>).
    /// </summary>
    (BuildServices Host, bool Level, Vector3? FloorNormal, (Vector2 Min, Vector2 Max) Box)? GizmoGround(BuildingBuildData building, Vector3 position,
        string? currentParent, string? ignoreSiteId)
    {
        if (Services is not { } host || building.LinksTogether || PlacementCheck.SnappingGhost(building) || JoinsSockets(building)
            || FloorUnder(player.Session.CurrentSnapshot, position, player.Picking.CarrierHidden) is not null)
        {
            return null;
        }

        var on = GizmoFloor(host, building, currentParent, position, ignoreSiteId);
        bool walkway = on is null && BuildGizmo.IsFurnitureRecord(building, currentParent)
            && player.Picking.SurfaceMoveHit?.Invoke(position with { Y = position.Y + 8 }, -Vector3.UnitY, 24) is not null;
        var box = host.Placement.Footprint(building.Id)?.Bounds ?? (new Vector2(-4), new Vector2(4));
        return (host, walkway, on is null ? null : on.Normal ?? Vector3.UnitY, box);
    }

    /// <summary>
    /// A wall ghost before its first click snaps to the nearest link point: it starts there, or ends there on a free start (<b>Verified</b>,
    /// <c>FUN_140427950</c>). Null when it is no wall or finds none.
    /// </summary>
    PlacementQuery? SnapToWall(PlacementQuery q)
    {
        var building = q.Building;
        if (building is not { LinksTogether: true, LinkType: 0 or 3 } || Building.WallLine.Find(WallLinks(q.Position), q.Position) is not { } snap)
            return null;

        _ghostSnap = snap;
        var rotation = Building.WallLine.LookRotation(snap.Direction);
        var position = snap.Code == 2 ? snap.Point - Vector3.Transform(new Vector3(0, 0, building.LinkLength), rotation) : snap.Point;
        // A snapped wall ghost outside a line passes every wall (Verified, FUN_140428290, FUN_1404283e0).
        return q with { Position = position, Rotation = rotation, Yaw = PlacementCheck.YawOf(rotation), Ignore = (record, _, _) => IsWall(record) };
    }

    /// <summary>
    /// A ghost with snap sockets joins the nearest building that takes one (<see cref="SocketSnap"/>, engine extension); null out of reach, for a
    /// building without sockets, and while the player holds Precision (Shift), which places it freely beside a socket.
    /// </summary>
    PlacementQuery? SnapToSocket(BuildServices host, PlacementQuery q, Vector3 cursor, (Vector3 Origin, Vector3 Direction) ray,
        out SocketSnap.SnapResult? result)
    {
        result = null;
        if (!JoinsSockets(q.Building) || player.SlowModifier || player.NativeMeitouHud && Gizmo.PrecisionToggled) return null;

        var pointer = new SocketSnap.Pointer(ray.Origin, ray.Direction, cursor);
        var context = SnapContextFor(host, q.On?.Parent, ignoreSiteId: null);
        if (SocketSnap.Find(q, SocketHosts(q, pointer), context, pointer, _heldSocket) is not { } snap) return null;

        result = snap;
        _ghostSocket = snap.At;
        // The joint fixes the height, so the height keys have nothing to give.
        _ghostMargins = new(0, 0);
        return snap.Query;
    }

    /// <summary>
    /// Host lookups for <see cref="SocketSnap.Find"/> at a candidate's snapped place.
    /// </summary>
    SocketSnap.SnapContext SnapContextFor(BuildServices host, string? currentParent, string? ignoreSiteId)
    {
        var snapshot = player.Session.CurrentSnapshot;
        Func<Vector3, Simulation.Carriers.CarrierId?>? carrierAt = snapshot.CarrierFloors.Count > 0
            ? at => FloorUnder(snapshot, at, player.Picking.CarrierHidden)
            : null;
        Func<Vector3, GhostFloor?>? floorAt = currentParent is not null
            ? at => host.Placement.FloorAlong(at + new Vector3(0f, 8f, 0f), -Vector3.UnitY, 24f)?.Floor is { } floor
                && !string.Equals(floor.Parent, ignoreSiteId, StringComparison.Ordinal) ? floor : null
            : null;
        return new SocketSnap.SnapContext(host.PartsAt, carrierAt, player.Picking.SurfaceBelow, IsWall, floorAt,
            CheckPlacement: !player.LevelEditorPanel.LevelBuild);
    }

    /// <summary>
    /// Whether <paramref name="building"/> joins others by its snap sockets: a wall that <c>links together</c> joins by its line instead, though a
    /// piece with sockets may still join it.
    /// </summary>
    static bool JoinsSockets(BuildingBuildData building) => building.SnapSockets.Count > 0 && !building.LinksTogether;

    /// <summary>
    /// The query passing the pieces its snap sockets meet where it stands, so a piece already at a joint may stay there or be put there by hand
    /// (<see cref="SocketSnap.Touching"/>).
    /// </summary>
    internal PlacementQuery AtJoints(PlacementQuery q) => JoinsSockets(q.Building) ? SocketSnap.Touching(q, SocketHosts(q)) : q;

    /// <summary>
    /// The buildings with snap sockets the ghost could join: the queued ghosts and the player's (or build-permitted allies') standing sites (anyone's
    /// in the level editor) on the same floor of the same building, or on the same carrier, or on the terrain, and there the level data's buildings
    /// round the ghost and, with a <paramref name="pointer"/>, along its view ray. Furniture of the level data inside a building is not covered.
    /// </summary>
    IEnumerable<SocketHost> SocketHosts(PlacementQuery q, SocketSnap.Pointer? pointer = null)
    {
        var snapshot = player.Session.CurrentSnapshot;
        bool hasCarriers = snapshot.CarrierFloors.Count > 0;
        foreach (var queued in q.Queued)
        {
            if (queued.Building.SnapSockets.Count > 0 && SamePlace(q, queued.Parent, queued.Floor)
                && (!hasCarriers || FloorUnder(snapshot, queued.Position) == q.Carrier))
                yield return new SocketHost(queued.Building, queued.Position, queued.Rotation, queued.Boxes);
        }

        var (centre, radius) = SocketSnap.LevelArea(q, pointer);
        float siteReachSq = radius * radius;
        bool anyone = player.LevelEditorPanel.LevelBuild;
        int viewerFaction = player.Viewer.Faction;
        foreach (var site in q.Sites)
        {
            if (site.Destroyed || site.Hibernated || site.Stowed) continue;
            if (!anyone && site.Owner != viewerFaction && !Ui.DiplomacySection.CanBuildInSite(snapshot, site)) continue;
            if (site.Carrier != q.Carrier || !SamePlace(q, site.Parent, site.Floor)) continue;
            if (Vector2.DistanceSquared(new Vector2(site.Position.X, site.Position.Z), centre) > siteReachSq) continue;
            if (BuildData(site.Record) is { SnapSockets.Count: > 0 } data)
                yield return new SocketHost(data, site.Position, site.Rotation, Id: site.Id);
        }

        if (q.On is not null || q.Carrier is not null) yield break;

        var level = q.Services.PlacedAround(centre, radius, record => BuildData(record) is { SnapSockets.Count: > 0 });
        foreach (var (key, record, position, rotation) in StillLevel(level))
        {
            if (key != Gizmo.SelectedLevelKey && BuildData(record) is { } data)
                yield return new SocketHost(data, position, rotation, Id: key, IsLevel: true);
        }
    }

    /// <summary>
    /// Whether a building with this parent and floor stands where the ghost does: both outside, or on the same floor of the same building.
    /// </summary>
    static bool SamePlace(PlacementQuery q, string? parent, int floor) =>
        string.Equals(parent, q.On?.Parent, StringComparison.Ordinal) && (parent is null || floor == q.Floor);

    /// <summary>
    /// The buildings of <paramref name="level"/> (level data) that stand as such: not one a site has taken over, nor one the level editor cleared.
    /// </summary>
    IEnumerable<(string Key, string Record, Vector3 Position, Quaternion Rotation)> StillLevel(
        IEnumerable<(string Key, string Record, Vector3 Position, Quaternion Rotation)> level)
    {
        HashSet<string>? sites = null;
        foreach (var building in level)
        {
            sites ??= SiteIds();
            if (!sites.Contains(building.Key) && player.LevelEditorPanel.Services?.IsCleared(building.Key) != true) yield return building;
        }
    }

    /// <summary>
    /// The ids of every site in the current snapshot, refreshed only when the world epoch or <see cref="WorldSnapshot.BuildingsRevision"/> changes.
    /// </summary>
    HashSet<string> SiteIds()
    {
        var snapshot = player.Session.CurrentSnapshot;
        var at = (player.Session.Epoch, snapshot.BuildingsRevision);
        if (at != _levelSitesAt)
        {
            _levelSitesAt = at;
            _levelSiteIds.Clear();
            foreach (var site in snapshot.Buildings) _levelSiteIds.Add(site.Id);
        }

        return _levelSiteIds;
    }

    /// <summary>
    /// A snapping ghost takes the place and turn of its nearest target (<see cref="GhostSnap"/>): a <c>snaps to</c> building, or a snap node of its
    /// <see cref="SnapNodeType"/> (such as <c>Node Light Mount</c>, or <c>Node Turret</c> for a turret) on an owned building or player site. A
    /// node-snapping ghost without a <c>gun turret</c> marks <see cref="PlacementQuery.NeedsSnap"/> so unsnapped placement fails with
    /// <see cref="PlacementFailure.NeedsSnapNode"/> (<c>0x1404d0ff0</c>).
    /// </summary>
    PlacementQuery? SnapToTarget(BuildServices host, PlacementQuery q, Vector3 cursor, (Vector3 Origin, Vector3 Direction) ray)
    {
        var building = q.Building;
        if (building.SnapsToFoliage) return null;

        var nodeType = SnapNodeType(host, building);
        if (nodeType is null && building.SnapsTo.Count == 0) return null;

        // On a carrier's floor with turret nodes a turret goes on one of them (Meitou, docs/modding.md "Carriers").
        bool needsSnap = nodeType is not null && (!building.HasGunTurret || OnNodedFloor(q.Carrier, nodeType.Value));
        var candidates = nodeType is null ? StandaloneSnapTargets(host, building, cursor) : _nodeTargets;
        if (GhostSnap.Find(building, cursor, candidates, ray) is not { } target)
            return needsSnap ? q with { NeedsSnap = true } : null;

        if (target.Host is { } hostBuilding) return SnapToNode(host, q, target, hostBuilding, needsSnap);

        bool onWall = IsWall(target.Record);
        return q with
        {
            Position = target.Position,
            Rotation = target.Rotation,
            Yaw = PlacementCheck.YawOf(target.Rotation),
            Floor = 0,
            On = null,
            Surface = null,
            StoodOn = null,
            Snapped = true,
            NeedsSnap = needsSnap,
            PassThrough = record => building.SnapsTo.Contains(record) || onWall && IsWall(record),
        };
    }

    /// <summary>
    /// The ghost on the snap node <paramref name="target"/> of <paramref name="hostBuilding"/>: the node's place and turn, a turret's turned
    /// <see cref="TurretNodeTurn"/> about its own up, and the node's floor, whichever is viewed (<b>Verified</b>, <c>0x1404dd7a0</c>: the snapped
    /// ghost takes the node's <c>getFloor</c>). A light on a house's outside wall is so on floor 0 and built from the ground under it (#4270).
    /// Walls do not block a turret on a wall's node (engine choice: the node stands on the walkway, so the next wall piece's footprint reaches it).
    /// </summary>
    PlacementQuery SnapToNode(BuildServices host, PlacementQuery q, SnapTarget target, SnapHost hostBuilding, bool needsSnap)
    {
        bool turret = q.Building.HasGunTurret;
        var rotation = turret ? target.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, TurretNodeTurn) : target.Rotation;
        return q with
        {
            Position = target.Position,
            Rotation = rotation,
            Yaw = PlacementCheck.YawOf(rotation),
            Floor = target.Floor,
            On = null,
            Surface = null,
            StoodOn = null,
            PassThrough = turret ? IsWall : null,
            Snapped = true,
            SnappedOn = hostBuilding,
            NeedsSnap = needsSnap,
        };
    }

    /// <summary>
    /// The <c>node type</c> of the snap nodes <paramref name="building"/> snaps to; null when it snaps to buildings (or not at all) (<b>Verified</b>,
    /// <c>0x1404dd250</c>): 3 (<c>Node Turret</c>) for a building with a <c>gun turret</c>, else the node type of its first <c>snaps to</c> record
    /// when that is an <c>is node</c> record (<c>Node Light Mount</c> 5).
    /// </summary>
    static int? SnapNodeType(BuildServices host, BuildingBuildData building)
    {
        if (building.HasGunTurret) return TurretNodeType;
        return building.SnapsTo.Count == 0 ? null : host.Placement.NodeTypeOf(building.SnapsTo[0]);
    }

    /// <summary>
    /// The <c>snaps to</c> buildings <paramref name="building"/> may snap to round <paramref name="near"/>: queued ghosts, player sites and level
    /// buildings of its target records.
    /// </summary>
    IEnumerable<SnapTarget> StandaloneSnapTargets(BuildServices host, BuildingBuildData building, Vector3 near)
    {
        var sites = player.Session.CurrentSnapshot.Buildings;
        var level = StillLevel(
            host.Placement.PlacedAround(new Vector2(near.X, near.Z), GhostSnap.Reach + LevelWallReach, building.SnapsTo.Contains));
        return BuildQueue.Select(g => BuildingTarget(host, g.Building.Id, g.Position, g.Rotation))
            .Concat(sites.Where(s => building.SnapsTo.Contains(s.Record)).Select(s => BuildingTarget(host, s.Record, s.Position, s.Rotation)))
            .Concat(level.Select(b => BuildingTarget(host, b.Record, b.Position, b.Rotation)));
    }

    /// <summary>
    /// A standalone snap target with its world bounding box: the merge of its parts' mesh bounds times its <c>scale</c>, turned and moved to its
    /// place, axis aligned.
    /// </summary>
    SnapTarget BuildingTarget(BuildServices host, string record, Vector3 position, Quaternion rotation)
    {
        if (MeshBounds(host, record) is not { } local) return new SnapTarget(record, position, rotation);

        float scale = BuildData(record)?.Scale ?? 1;
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        for (int corner = 0; corner < 8; corner++)
        {
            var at = new Vector3((corner & 1) == 0 ? local.Min.X : local.Max.X, (corner & 2) == 0 ? local.Min.Y : local.Max.Y,
                (corner & 4) == 0 ? local.Min.Z : local.Max.Z);
            var world = Vector3.Transform(at * scale, rotation) + position;
            min = Vector3.Min(min, world);
            max = Vector3.Max(max, world);
        }

        return new SnapTarget(record, position, rotation, Box: (min, max));
    }

    /// <summary>
    /// Collects the snap nodes of <paramref name="nodeType"/> (any record of that <c>node type</c>, as the original matches them, <c>0x14038aca0</c>)
    /// within <paramref name="radius"/> of <paramref name="centre"/> on player sites and owned level buildings (all non-destroyed buildings while
    /// the level editor builds, matching <c>showBlueNodes</c> <c>0x14038cdf0</c>) into <see cref="_nodeTargets"/>; none of a player building on a
    /// carrier cut away from view (<see cref="FurnitureUse.CarrierSiteHidden"/>).
    /// </summary>
    void FillNodeSnapTargets(BuildServices host, int nodeType, Vector2 centre, float radius)
    {
        _nodeTargets.Clear();
        _snapHostSeen.Clear();
        bool levelBuild = player.LevelEditorPanel.LevelBuild;
        int playerFaction = player.Viewer.Faction;
        var snapshot = player.Session.CurrentSnapshot;
        var sites = snapshot.Buildings;
        float maxDistSq = radius * radius;
        foreach (var s in sites)
        {
            _snapHostSeen.Add(s.Id);
            if (s.Destroyed || !levelBuild && s.Owner != playerFaction && !Ui.DiplomacySection.CanBuildInSite(snapshot, s)) continue;
            if (player.Furniture.CarrierSiteHidden?.Invoke(s.Id) == true) continue;   // on a carrier cut away from view: the ghost passes it
            if (Vector2.DistanceSquared(new Vector2(s.Position.X, s.Position.Z), centre) > maxDistSq) continue;

            var nodes = host.Placement.SnapNodesOf(s.Record);
            if (nodes.Count == 0) continue;

            var snapHost = new SnapHost(s.Id, s.LevelPlacement?.InstanceId ?? s.Id, s.LevelPlacement is not null, true, s.Destroyed, false);
            AddMatchingNodes(nodes, s.Position, s.Rotation, snapHost);
        }

        AddFloorNodes(nodeType, centre, radius);
        foreach (var b in host.Placement.SnapHostsAround(centre, radius, OfType))
        {
            if (_snapHostSeen.Contains(b.Key) || b.Host.Destroyed || !levelBuild && !b.Host.Owned) continue;
            if (player.LevelEditorPanel.Services?.IsCleared(b.Key) == true) continue;

            var nodes = host.Placement.SnapNodesOf(b.Record);
            if (nodes.Count == 0) continue;

            AddMatchingNodes(nodes, b.Position, b.Rotation, b.Host);
        }

        void AddMatchingNodes(IReadOnlyList<PlacedSnapNode> nodes, Vector3 hostPos, Quaternion hostRot, SnapHost snapHost)
        {
            var rot = NormalizeQuaternion(hostRot);
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (!OfType(n.Record)) continue;

                var worldPos = hostPos + Vector3.Transform(n.Position, rot);
                var worldRot = NormalizeQuaternion(rot * n.Rotation);
                _nodeTargets.Add(new SnapTarget(n.Record, worldPos, worldRot, snapHost) { Floor = n.Floor });
            }
        }

        bool OfType(string record) => host.Placement.NodeTypeOf(record) == nodeType;
    }

    /// <summary>
    /// The mount nodes of <paramref name="nodeType"/> on the carriers' open floors within <paramref name="radius"/> of <paramref name="centre"/>
    /// (docs/modding.md "Carriers"), as standalone snap targets: a building snapped there takes the node's place and its yaw as it is. None on a
    /// floor cut away from view (<see cref="WorldPicking.CarrierHidden"/>): the ghost passes through it.
    /// </summary>
    void AddFloorNodes(int nodeType, Vector2 centre, float radius)
    {
        foreach (var floor in player.Session.CurrentSnapshot.CarrierFloors)
        {
            if (floor.Closed || Vector2.Distance(new Vector2(floor.Position.X, floor.Position.Z), centre) > radius + floor.Radius) continue;
            if (player.Picking.CarrierHidden?.Invoke(floor.Carrier) == true) continue;

            foreach (var node in floor.Nodes)
            {
                if (node.NodeType != nodeType) continue;

                var turn = Quaternion.Normalize(floor.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, node.Yaw));
                _nodeTargets.Add(new SnapTarget(GhostSnap.CarrierNode, floor.Position + Vector3.Transform(node.Position, floor.Rotation), turn));
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="carrier"/>'s floor has mount nodes of <paramref name="nodeType"/>.
    /// </summary>
    bool OnNodedFloor(Simulation.Carriers.CarrierId? carrier, int nodeType) =>
        carrier is { } id && player.Session.CurrentSnapshot.CarrierFloors.Any(f => f.Carrier == id && f.Nodes.Any(n => n.NodeType == nodeType));

    /// <summary>
    /// Unit quaternion, falling back to identity for a degenerate zero length.
    /// </summary>
    static Quaternion NormalizeQuaternion(Quaternion q) => q.LengthSquared() > 1e-10f ? Quaternion.Normalize(q) : Quaternion.Identity;

    /// <summary>
    /// Collects the snap targets of the held ghost's <see cref="SnapNodeType"/> once per frame and updates the blue snap node spheres in
    /// <see cref="PlayerInterface.Markers"/> (<b>Verified</b>: <c>PreviewBuilding_Snapping</c> slot 7, <c>0x1404deb80</c>, shows the blue nodes of
    /// its snap node type, a turret's <c>Node Turret</c> ones too).
    /// </summary>
    void UpdateBlueNodes(BuildServices host)
    {
        if (WallLine is not null || CurrentBuilding() is not { } building || building.SnapsToFoliage
            || SnapNodeType(host, building) is not { } nodeType)
        {
            _nodeTargets.Clear();
            if (_blueNodesDrawn) ClearBlueNodes();
            return;
        }

        var cam = player.Session.Camera.Current.Target;
        FillNodeSnapTargets(host, nodeType, new Vector2(cam.X, cam.Z), BlueNodeDrawReach);
        if (player.Markers is not { } markers) return;

        _blueNodes.Clear();
        for (int i = 0; i < _nodeTargets.Count; i++) _blueNodes.Add(_nodeTargets[i].Position);
        markers.BlueNodes = _blueNodes.Count == 0 ? [] : [.. _blueNodes];
        _blueNodesDrawn = _blueNodes.Count > 0;
    }

    /// <summary>
    /// Clears any blue snap node markers handed to <see cref="PlayerInterface.Markers"/>.
    /// </summary>
    void ClearBlueNodes()
    {
        if (player.Markers is { } markers) markers.BlueNodes = [];
        _blueNodes.Clear();
        _nodeTargets.Clear();
        _blueNodesDrawn = false;
    }

    /// <summary>
    /// Whether a BUILDING record is a wall (<c>links together</c>).
    /// </summary>
    bool IsWall(string record) => BuildData(record) is { LinksTogether: true };

    /// <summary>
    /// Whether a BUILDING record is a wall connector or lower wedge (<c>link type</c> 1 or 2).
    /// </summary>
    bool IsConnectorOrWedge(string record) => BuildData(record) is { LinksTogether: true, LinkType: 1 or 2 };

    /// <summary>
    /// The ghost settled on the ground by itself (the original nudges it every frame, FUN_1404d1680): the height it keeps is what the placement is
    /// judged at and what a click queues.
    /// </summary>
    PlacementQuery Settled(PlacementQuery q)
    {
        if (PlacementCheck.Settle(q) is not { } settled) return q;

        _ghostLift += settled.Step;
        _ghostMargins = settled.After;
        return q with { Position = q.Position + new Vector3(0, settled.Step, 0), Lift = _ghostLift };
    }

    #endregion

    #region Walls

    /// <summary>
    /// A buildable building by record id; null for one not in the menu's catalog.
    /// </summary>
    BuildingBuildData? BuildData(string id)
    {
        _buildIndex ??= Services?.Menu.Catalog.GroupBy(b => b.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return _buildIndex?.GetValueOrDefault(id);
    }

    /// <summary>
    /// The link points a line can snap to (<b>Verified</b>, <c>FUN_1404289f0</c>): the queued wall ghosts and every building that links together in
    /// the loaded zones, any owner (including player-owned sites, town-built sites, and static level walls near <paramref name="near"/>; a level
    /// wall that is a site already is the site's, and cleared level walls are omitted).
    /// </summary>
    List<WallLink> WallLinks(Vector3 near)
    {
        var sites = player.Session.CurrentSnapshot.Buildings;
        var level = Services is { } host
            ? StillLevel(host.Placement.LinkedAround(new Vector2(near.X, near.Z), LevelWallReach))
                .Select(w => (Data: BuildData(w.Record), w.Position, w.Rotation))
            : [];
        return Building.WallLine.Links(
            BuildQueue.Select(q => (q.Building, q.Position, q.Rotation))
                .Concat(sites.Where(s => !s.Hibernated && !s.Stowed)
                    .Select(s => (Data: BuildData(s.Record), s.Position, s.Rotation))
                    .Where(w => w.Data is not null)
                    .Select(w => (w.Data!, w.Position, w.Rotation)))
                .Concat(level.Where(w => w.Data is not null).Select(w => (w.Data!, w.Position, w.Rotation))));
    }

    /// <summary>
    /// What a line's piece <paramref name="piece"/> passes (<b>Verified</b>, <c>FUN_140428290</c>, <c>FUN_1404283e0</c>): connectors and wedges, and
    /// the walls <paramref name="pass"/> lets through at the line's snapped joints.
    /// </summary>
    Func<string, Vector3, Quaternion, bool> WallIgnore(int piece, WallJointPass pass) => (record, position, rotation) =>
    {
        if (BuildData(record) is not { LinksTogether: true } other) return false;
        if (other.LinkType is 1 or 2) return true;

        var (start, end) = Building.WallLine.Ends(other, position, rotation);
        return pass.Passes(piece, start, end);
    };

    /// <summary>
    /// The distance between two points on the ground plane (x, z).
    /// </summary>
    internal static float FlatDistance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>
    /// Lays the line from its start to the cursor (docs/game/buildings-production.md "Walls"): the end snaps to another wall's start (a backwards
    /// line: to an end), every piece is checked on its own (one failure refuses the line, each is drawn by its own result).
    /// </summary>
    void LayWall(BuildServices host, (BuildingBuildData Master, Vector3 Start, WallSnap? StartSnap, bool Reversed) line, Vector3 hit)
    {
        var end = new Vector3(hit.X, hit.Y + _ghostLift, hit.Z);
        var endSnap = Building.WallLine.Find(WallLinks(end), end, line.Reversed ? 1 : 2);
        if (endSnap is { } es && FlatDistance(es.Point, line.Start) < 1) endSnap = null;
        _wallEndSnap = endSnap;
        _wallEnd = endSnap?.Point ?? end;
        var pieces = Building.WallLine.Layout(line.Master, BuildData, host.Placement.Ground, line.Start, line.StartSnap, _wallEnd, endSnap,
            line.Reversed);

        var shortest = Building.WallLine.Shortest(line.Master, BuildData);
        var pass = new WallJointPass(pieces, shortest, line.StartSnap is null ? null : line.Start, endSnap?.Point);
        bool available = Unlocked().Contains(line.Master.Id);
        for (int i = 0; i < pieces.Count; i++)
            WallPieces.Add(CheckWallPiece(host, pieces[i], available, WallIgnore(i, pass)));
    }

    /// <summary>
    /// One piece of the line run through the ordinary checks (none in the level editor), with its footprint.
    /// </summary>
    (WallPiece Piece, PlacementFailure Failure, Vector2[]? Hull, string? Refusal) CheckWallPiece(BuildServices host, WallPiece piece, bool available,
        Func<string, Vector3, Quaternion, bool> ignore)
    {
        var snapshot = player.Session.CurrentSnapshot;
        float yaw = PlacementCheck.YawOf(piece.Rotation);
        string? refusal = null;
        var failure = player.LevelEditorPanel.LevelBuild ? PlacementFailure.None
            : !available ? PlacementFailure.NotAvailable
            : PlacementCheck.Evaluate(new PlacementQuery(piece.Data, piece.Position, piece.Rotation, yaw, 0, host.PartsAt(piece.Data.Id, piece.Position),
                BuildQueue, snapshot.Characters, snapshot.Buildings, host.Towns(), host.PlayerFactionId(), host.Placement)
            { WallPiece = true, Ignore = ignore }, out refusal);
        var hull = host.Placement.Footprint(piece.Data.Id)?.Place(piece.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
        return (piece, failure, hull, refusal);
    }

    /// <summary>
    /// A click (or Space) for walls (<b>Verified</b>, <c>FUN_140428100</c>): the first starts a line at the ghost (a single piece, a tower or gate,
    /// only when snapped); the next queues every piece when all can stand and, unless the end snapped or the wall is a single, goes on with a new
    /// line from the far end. False: not a wall click.
    /// </summary>
    bool WallClick()
    {
        if (WallLine is { } line)
        {
            if (WallPieces.Count == 0) return true;
            if (WallPieces.FirstOrDefault(p => p.Failure != PlacementFailure.None) is { Piece.Data: not null } bad)
            {
                player.Notice(PlacementCheck.Message(bad.Failure, bad.Refusal), error: true);
                return true;
            }
            foreach (var (piece, _, hull, _) in WallPieces)
            {
                var boxes = Boxes(piece.Data, piece.Position, piece.Rotation);
                var added = new QueuedGhost(piece.Data, piece.Position, piece.Rotation, 0, hull) { Boxes = boxes };
                BuildQueue.Add(added);
                RecordEdit(new QueueAddEdit(BuildQueue.Count - 1, added));
            }
            WallLine = null;
            if (_wallEndSnap is null && line.Master.LinkType != 3)
            {
                // The chain goes on from the far end of the last piece, snapped there along the old line's start to end (Verified, FUN_140428fe0).
                var last = WallPieces[^1].Piece;
                var (start, end) = Building.WallLine.Ends(last.Data, last.Position, last.Rotation);
                var dir = ChainDirection(line.Start, _wallEnd);
                WallLine = line.Reversed
                    ? (line.Master, start, new WallSnap(start, -dir, 2), true)
                    : (line.Master, end, new WallSnap(end, dir, 1), false);
            }
            WallPieces.Clear();
            return true;
        }
        if (Ghost is { Building: { LinksTogether: true } wall } g && g.Failure != PlacementFailure.NotAvailable
            && (wall.LinkType == 0 || wall.LinkType == 3 && _ghostSnap is not null))
        {
            var start = _ghostSnap?.Point ?? g.Position;
            WallLine = (wall, start, _ghostSnap, _ghostSnap?.Reverses ?? false);

            // Starting a line tells which way the arrows point (Verified, FUN_140428100; the game's own text).
            player.Notice("Blue arrows point outwards, towards enemy.");
            return true;
        }
        return false;
    }

    /// <summary>
    /// The horizontal direction from a line's start to its end; zero when they stand on one spot.
    /// </summary>
    static Vector3 ChainDirection(Vector3 start, Vector3 end)
    {
        var flat = new Vector3(end.X - start.X, 0, end.Z - start.Z);
        return flat.LengthSquared() < 1e-9f ? Vector3.Zero : Vector3.Normalize(flat);
    }

    /// <summary>
    /// A right click in build mode over the world with a building held: it is discarded; the queued ghosts stay (Clear Building: Right-Click).
    /// In Meitou mode, right-clicking also cancels an active gizmo drag or clears gizmo selection.
    /// </summary>
    internal bool BuildDiscard()
    {
        if (!Active) return false;
        if (CancelPlaceDrag()) return true;
        if (Gizmo.Dragging)
        {
            Gizmo.EndDrag(this, cancel: true);
            return true;
        }

        if (CurrentBuilding() is not null)
        {
            BuildDiscarded = true;
            Ghost = null;
            _ghostSocket = _heldSocket = null;
            return true;
        }

        return false;
    }

    /// <summary>
    /// A right click in build mode with no building held: the queued ghost under the cursor leaves the queue and is held again, as it was turned,
    /// to be placed anew (the original's click handler <c>FUN_1404e27e0</c>). When clicking empty ground with a gizmo selected, clears the gizmo
    /// selection. True: handled.
    /// </summary>
    internal bool BuildPickUp(Vector2 p)
    {
        if (!Active || CurrentBuilding() is not null || player.Ray(p) is not { } ray) return false;

        int index = FindQueuedUnderRay(ray);
        if (index >= 0)
        {
            var picked = BuildQueue[index];
            BuildQueue.RemoveAt(index);
            Gizmo.ClearSelection();
            Hold(picked);
            return true;
        }

        if (player.NativeMeitouHud && Gizmo.HasSelection)
        {
            Gizmo.ClearSelection();
            return true;
        }

        return false;
    }

    /// <summary>
    /// The distance along the ray at which it meets the queued ghost's footprint at the height it stands; null when it misses.
    /// </summary>
    static float? FootprintRayT(QueuedGhost ghost, (Vector3 Origin, Vector3 Direction) ray)
    {
        if (ghost.Hull is not { } hull || MathF.Abs(ray.Direction.Y) < 1e-6f) return null;

        float t = (ghost.Position.Y - ray.Origin.Y) / ray.Direction.Y;
        var at = ray.Origin + ray.Direction * t;
        return t > 0 && PlacementCheck.Contains(hull, new Vector2(at.X, at.Z)) ? t : null;
    }

    /// <summary>
    /// Chooses a queued ghost's building in the lists again and takes its turn for the ghost at the cursor.
    /// </summary>
    void Hold(QueuedGhost ghost)
    {
        if (!ShownGroups(ghost.Building.Category).Any(g => g.Members.Contains(ghost.Building))) Search.Clear();
        _buildCategory = ghost.Building.Category;
        BuildDiscarded = false;
        _buildGroup = Math.Max(0, BuildGroups().ToList().FindIndex(g => g.Members.Contains(ghost.Building)));
        FollowChoiceInLists(category: true);
        BuildMember = ghost.Building;
        _ghostYaw = PlacementCheck.YawOf(ghost.Rotation);
        _ghostLift = 0;
        _ghostSocket = _heldSocket = null;
    }

    /// <summary>
    /// A right click in build mode while a line is laid: drops the line (true: taken).
    /// </summary>
    internal bool WallCancel()
    {
        if (!Active || WallLine is null) return false;
        WallLine = null;
        WallPieces.Clear();
        return true;
    }

    /// <summary>
    /// Hands the renderer the ghost at the cursor and the queued ones.
    /// </summary>
    void ShowGhosts()
    {
        if (Services is not { } host) return;
        var draws = new List<WorldObjectRenderer.GhostDraw>();
        _facingArrows.Clear();
        if (Active)
        {
            bool ruined = player.LevelEditorPanel.LevelBuild && player.LevelEditorPanel.PlaceAsRuin;
            for (int i = 0; i < BuildQueue.Count; i++)
            {
                var queued = BuildQueue[i];
                AddFacingArrow(queued.Building, queued.Position, queued.Rotation);
                var state = player.NativeMeitouHud && Gizmo.SelectedQueuedIndex == i
                    ? (Gizmo.Dragging && Gizmo.DragFailure != PlacementFailure.None && !player.LevelEditorPanel.LevelBuild
                        ? WorldObjectRenderer.GhostState.Invalid
                        : WorldObjectRenderer.GhostState.QueuedSelected)
                    : WorldObjectRenderer.GhostState.Queued;
                bool dragged = Gizmo.Dragging && Gizmo.SelectedQueuedIndex == i;
                var parts = host.PreviewPartsAt(queued.Building.Id, dragged ? Vector3.Zero : queued.Position, ruined);
                draws.Add(new(parts, World(queued.Position, queued.Rotation), state));
            }

            var sites = player.Session.CurrentSnapshot.Buildings;
            _useNodeMarkers.AddQueued(host, BuildQueue, sites, draws);
            Gizmo.AppendDragGhost(this, draws);

            DrawHeldGhosts(host, draws);
        }
        else
        {
            _useNodeMarkers.Clear();
        }

        player.LevelEditorPanel.Transform.AppendGhost(host, draws);
        player.LevelEditorPanel.Records.AppendGhost(draws);
        host.DrawGhosts(draws);
        _ghostsDrawn = draws.Count > 0;
        if (player.Markers is { } markers) markers.GhostArrows = _facingArrows.Count == 0 ? [] : [.. _facingArrows];
    }

    /// <summary>
    /// The floor or snap target that will own the held building when it joins the queue.
    /// </summary>
    string? GhostParent => Ghost?.On?.Parent ?? _ghostSnappedOn?.Parent;

    /// <summary>
    /// Whether the held building sits outside a covered interior (<see cref="GhostFloor.Outside"/>, or an exterior snap attachment).
    /// </summary>
    bool GhostOutside => Ghost is { } g && (g.On is { Outside: true } || (g.On is null && _ghostSnappedOn is not null));

    /// <summary>
    /// The preview at the cursor and any wall pieces along the current line.
    /// </summary>
    void DrawHeldGhosts(BuildServices host, List<WorldObjectRenderer.GhostDraw> draws)
    {
        int heldSlot = 0;

        if (Ghost is { } g)
        {
            var held = new QueuedGhost(g.Building, g.Position, g.Rotation, g.Floor, g.Hull, GhostParent, GhostOutside);
            DrawHeld(host, draws, held, g.Failure, g.On, g.OffTerrain, g.PassThrough, heldSlot++);
        }

        foreach (var (piece, failure, hull, _) in WallPieces)
        {
            var held = new QueuedGhost(piece.Data, piece.Position, piece.Rotation, 0, hull);
            DrawHeld(host, draws, held, failure, null, false, null, heldSlot++);
        }

        _useNodeMarkers.TrimHeld(heldSlot);
    }

    /// <summary>
    /// Draws a held preview with its available interaction spots and facing arrow.
    /// </summary>
    void DrawHeld(BuildServices host, List<WorldObjectRenderer.GhostDraw> draws, QueuedGhost held, PlacementFailure failure, GhostFloor? floor,
        bool offTerrain, Func<string, bool>? passThrough, int slot)
    {
        bool ruined = player.LevelEditorPanel.LevelBuild && player.LevelEditorPanel.PlaceAsRuin;
        var state = failure == PlacementFailure.None ? WorldObjectRenderer.GhostState.Valid : WorldObjectRenderer.GhostState.Invalid;
        draws.Add(new(host.PreviewPartsAt(held.Building.Id, Vector3.Zero, ruined), World(held.Position, held.Rotation), state));

        _useNodeMarkers.AddHeld(host, held, floor, offTerrain, passThrough, slot, BuildQueue, player.Session.CurrentSnapshot.Buildings, draws);
        AddFacingArrow(held.Building, held.Position, held.Rotation);
    }

    /// <summary>
    /// Adds the blue facing arrow of a ghost of <paramref name="building"/> when it links together (walls, gates, towers; <see cref="WallFacingArrows"/>).
    /// </summary>
    void AddFacingArrow(BuildingBuildData building, Vector3 position, Quaternion rotation)
    {
        if (building.LinksTogether) _facingArrows.Add(WallFacingArrows.Place(position, rotation, building.LinkLength));
    }

    /// <summary>
    /// A ghost's transform: its rotation, then its position.
    /// </summary>
    internal static Matrix4x4 World(Vector3 position, Quaternion rotation) =>
        Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);

    #endregion

    #region Mouse

    /// <summary>
    /// Whether mouse movement over the world adjusts a building with the held modifiers: a held ghost's height (Alt) or slope (Ctrl), or the slope
    /// of the gizmo's selected piece (Ctrl alone, over the gizmo's own handles too). Windows, text fields and pointer captures keep their input.
    /// </summary>
    internal bool MouseAdjusts(bool ctrl, bool alt) => Active && !PlaceDragging && !Gizmo.Dragging
        && (Ghost is not null ? ctrl || alt : ctrl && !alt && Gizmo.CanTilt(this))
        && player.UiVisible && !player.TitleOpen && !player.UiEditing
        && !player.ModalOpen && !player.UiCapturesPointer
        && (Ghost is null && Gizmo.HoveredAxis != GizmoAxis.None || !player.OverHud(player.Mouse));

    /// <summary>
    /// Vertical mouse movement raises or lowers the ghost with Alt, or changes its terrain tilt factor (or that of the gizmo's selected piece) with
    /// Ctrl. Up increases either value; Shift slows both by the height keys' slow factor; Meitou's precision toggle also slows them. Alt takes
    /// precedence when both modifiers are held.
    /// </summary>
    internal void MoveWithMouse(float dy, bool height, bool slow)
    {
        if (!MouseAdjusts(!height, height)) return;

        bool precision = player.NativeMeitouHud && Gizmo.IsPrecision(slow);
        float speedScale = slow ? SlowMove / MoveUnitsPerSecond
            : precision ? BuildGizmo.PrecisionScale
            : 1;
        float movement = -dy * speedScale;
        if (height) MoveGhost(movement * MouseLiftPerPixel);
        else if (Ghost is null) Gizmo.TiltWithMouse(movement * MouseTiltPerPixel);
        else _ghostTilt = Math.Clamp(_ghostTilt + movement * MouseTiltPerPixel, 0, 1);
    }

    /// <summary>
    /// A left press in the world during build mode: starts a click-and-drag placement (quick release places at the current yaw; dragging rotates the
    /// building smoothly around its locked anchor before placing on release). In Meitou mode when no building is actively held, clicking a queued
    /// ghost or already-placed player furniture selects it for the translation gizmo.
    /// </summary>
    internal bool BuildClick()
    {
        if (!Active) return false;
        if (Gizmo.Dragging) return true;
        if (WallClick()) return true;
        if (CurrentBuilding() is not { } building)
        {
            if (player.NativeMeitouHud && !Gizmo.TrySelectAt(this, player.Mouse))
                Gizmo.ClearSelection();
            return true;
        }

        if (Ghost is { Failure: not PlacementFailure.None } failed)
        {
            player.InterfaceSounds.Sound("Building_Cant_Build_There");
            player.Notice(PlacementCheck.Message(failed.Failure, failed.Refusal), error: true);
            return true;
        }

        if (Ghost is { Failure: PlacementFailure.None } g && !building.LinksTogether
            && player.Ray(player.Mouse) is { } ray && player.Picking.GroundHit(ray.Origin, ray.Direction) is { } terrainHit)
        {
            _placeDrag = new PlaceDragState
            {
                Building = building,
                Ray = ray,
                TerrainHit = terrainHit,
                Anchor = g.Position,
                StartScreen = player.Mouse,
                StartYaw = _ghostYaw,
                RawYaw = _ghostYaw,
                LastMouseX = player.Mouse.X,
            };
            return true;
        }

        QueueGhost();
        return true;
    }

    /// <summary>
    /// Finishes an active click-and-drag placement on left mouse release, queueing the building at its final rotated yaw.
    /// </summary>
    internal bool BuildRelease()
    {
        if (_placeDrag is not { } drag) return false;
        _placeDrag = null;
        if (!Active || CurrentBuilding() != drag.Building) return true;

        if (Ghost is { Failure: not PlacementFailure.None } failed)
        {
            player.InterfaceSounds.Sound("Building_Cant_Build_There");
            player.Notice(PlacementCheck.Message(failed.Failure, failed.Refusal), error: true);
        }
        else
        {
            QueueGhost();
        }

        return true;
    }

    /// <summary>
    /// Cancels an active click-and-drag placement without queueing, restoring the pre-drag yaw.
    /// </summary>
    internal bool CancelPlaceDrag()
    {
        if (_placeDrag is not { } drag) return false;
        _ghostYaw = drag.StartYaw;
        _placeDrag = null;
        return true;
    }

    /// <summary>
    /// Updates <see cref="_ghostYaw"/> while the player drags the cursor during placement.
    /// </summary>
    void UpdatePlaceDragYaw(PlaceDragState drag, bool precision)
    {
        if (!drag.Rotated && Vector2.Distance(player.Mouse, drag.StartScreen) >= 6f)
            drag.Rotated = true;
        if (!drag.Rotated) return;

        bool rotatedByPlane = false;
        if (player.Ray(player.Mouse) is { } ray && MathF.Abs(ray.Direction.Y) > 1e-4f)
        {
            float t = (drag.Anchor.Y - ray.Origin.Y) / ray.Direction.Y;
            if (t > 0f && t < 5000f)
            {
                var hit = ray.Origin + ray.Direction * t;
                float dx = hit.X - drag.Anchor.X;
                float dz = hit.Z - drag.Anchor.Z;
                if (dx * dx + dz * dz >= 1.5f * 1.5f)
                {
                    float angle = MathF.Atan2(dx, dz);
                    if (drag.LastCursorAngle is { } prev)
                    {
                        float step = WrapAngle(angle - prev);
                        drag.RawYaw += precision ? step * BuildGizmo.PrecisionScale : step;
                    }

                    drag.LastCursorAngle = angle;
                    rotatedByPlane = true;
                }
            }
        }

        if (!rotatedByPlane)
        {
            float dx = player.Mouse.X - drag.LastMouseX;
            drag.RawYaw += dx * 0.008f * (precision ? BuildGizmo.PrecisionScale : 1f);
            drag.LastCursorAngle = null;
        }

        _ghostYaw = player.NativeMeitouHud && Gizmo.IsGridSnap
            ? BuildGizmo.SnapAngle(drag.RawYaw, precision ? 5f : 15f)
            : drag.RawYaw;
        drag.LastMouseX = player.Mouse.X;
    }

    /// <summary>
    /// Wraps an angle difference in radians to <c>(-pi, pi]</c>.
    /// </summary>
    internal static float WrapAngle(float radians)
    {
        while (radians > MathF.PI) radians -= MathF.Tau;
        while (radians <= -MathF.PI) radians += MathF.Tau;
        return radians;
    }

    /// <summary>
    /// The footprint boxes of <paramref name="building"/> queued at <paramref name="position"/> turned by <paramref name="rotation"/>, which later ghosts
    /// are tested against, both indoors and outdoors. Null without the build services.
    /// </summary>
    FootprintBox[]? Boxes(BuildingBuildData building, Vector3 position, Quaternion rotation) =>
        Services is { } host ? PlacementCheck.FootprintBoxes(host.PartsAt(building.Id, position), host.Placement.PartBounds, position, rotation) : null;

    /// <summary>
    /// Queues the ghost as it stands (the original's click: the ghost joins the queue and a new one starts).
    /// </summary>
    void QueueGhost()
    {
        if (WallClick()) return;
        if (Ghost is not { Failure: PlacementFailure.None } g) return;
        string? parent = GhostParent;
        bool outside = GhostOutside;
        var boxes = Boxes(g.Building, g.Position, g.Rotation);
        var added = new QueuedGhost(g.Building, g.Position, g.Rotation, g.Floor, g.Hull, parent, outside) { Boxes = boxes };
        BuildQueue.Add(added);
        RecordEdit(new QueueAddEdit(BuildQueue.Count - 1, added));
        player.InterfaceSounds.Sound("Building_Place", "Building_Place", g.On is null || !g.On.Covered ? "Outdoors" : "Indoors");
        _ghostLift = 0;
    }

    /// <summary>
    /// The size of a ghost's bounding box (<c>Aabb::getSize</c> of the ghost's bounds, <c>FUN_1404d6d90</c>): the merge of its parts' mesh bounds in
    /// their own space, the full X, Y and Z extent. Zero without readable mesh bounds.
    /// </summary>
    Vector3 GhostBoundsSize(BuildingBuildData building)
    {
        if (Services is not { } host) return default;
        return MeshBounds(host, building.Id) is { } box ? box.Max - box.Min : default;
    }

    /// <summary>
    /// The centre of a ghost's bounds in its own space, level (Y 0): the merge of its parts' mesh bounds times its <c>scale</c> (<b>Verified</b>,
    /// <c>0x1404d3cd0</c>: <c>getLocalAabb</c> of the ghost's entities, scaled, its centre kept at ghost <c>+0xc4</c> with Y cleared). The ghost
    /// stands with this point over the cursor (<c>0x1404d54d4</c>: position = cursor point - yaw x centre). Zero for a wall (its own ghost class)
    /// or without readable mesh bounds.
    /// </summary>
    Vector3 GhostCentre(BuildServices host, BuildingBuildData building)
    {
        if (building.LinksTogether || MeshBounds(host, building.Id) is not { } box) return Vector3.Zero;

        var centre = (box.Min + box.Max) / 2 * building.Scale;
        return centre with { Y = 0 };
    }

    /// <summary>
    /// The merge of a building's parts' mesh bounds in their own space (unscaled); null without readable mesh bounds.
    /// </summary>
    static (Vector3 Min, Vector3 Max)? MeshBounds(BuildServices host, string record)
    {
        Vector3? min = null, max = null;
        foreach (var part in host.Parts(record))
        {
            if (host.Placement.PartBounds(part.MeshPath) is not { } box) continue;
            min = min is { } lo ? Vector3.Min(lo, box.Min) : box.Min;
            max = max is { } hi ? Vector3.Max(hi, box.Max) : box.Max;
        }
        return min is { } a && max is { } b ? (a, b) : null;
    }

    /// <summary>
    /// Drops the wall line being laid, else undoes the most recent build edit (queued placement, deletion, or gizmo move) and pushes it to the redo
    /// stack.
    /// </summary>
    internal void BuildUndo()
    {
        if (CancelPlaceDrag()) return;
        if (WallCancel()) return;
        if (Gizmo.Dragging) Gizmo.EndDrag(this, cancel: true);
        else Gizmo.CommitNudge(this);   // one still going on is the last edit

        if (_undoStack.Count > 0)
        {
            var edit = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            ApplyEdit(edit, undo: true);
            _redoStack.Add(edit);
            player.InterfaceSounds.Sound("Building_Undo");
            return;
        }

        if (BuildQueue.Count == 0) return;

        int last = BuildQueue.Count - 1;
        var removed = BuildQueue[last];
        BuildQueue.RemoveAt(last);
        _redoStack.Add(new QueueAddEdit(last, removed));
        player.InterfaceSounds.Sound("Building_Undo");
    }

    /// <summary>
    /// Reapplies the most recently undone build edit (<c>Ctrl+Y</c> or <c>Ctrl+Shift+Z</c>).
    /// </summary>
    internal void BuildRedo()
    {
        Gizmo.CommitNudge(this);   // an edit made since leaves nothing to redo
        if (_redoStack.Count == 0) return;
        if (Gizmo.Dragging) Gizmo.EndDrag(this, cancel: true);

        var edit = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        ApplyEdit(edit, undo: false);
        _undoStack.Add(edit);
        player.InterfaceSounds.Sound("Building_Place", "Building_Place", "Outdoors");
    }

    /// <summary>
    /// Applies one <see cref="BuildEdit"/> in reverse (<paramref name="undo"/> true) or forward (<paramref name="undo"/> false).
    /// </summary>
    void ApplyEdit(BuildEdit edit, bool undo)
    {
        switch (edit)
        {
            case QueueAddEdit add:
                if (undo)
                {
                    if (BuildQueue.Count > 0) BuildQueue.RemoveAt(Math.Clamp(add.Index, 0, BuildQueue.Count - 1));
                }
                else
                {
                    BuildQueue.Insert(Math.Clamp(add.Index, 0, BuildQueue.Count), add.Ghost);
                }
                break;

            case QueueRemoveEdit rem:
                if (undo)
                {
                    BuildQueue.Insert(Math.Clamp(rem.Index, 0, BuildQueue.Count), rem.Ghost);
                }
                else if (BuildQueue.Count > 0)
                {
                    BuildQueue.RemoveAt(Math.Clamp(rem.Index, 0, BuildQueue.Count - 1));
                }
                break;

            case QueueMoveEdit mov:
                if (mov.Index >= 0 && mov.Index < BuildQueue.Count)
                    BuildQueue[mov.Index] = undo ? mov.Before : mov.After;
                break;

            case SiteMoveEdit site:
                player.Say(undo
                    ? Gizmo.MakeMoveCommand(site.SiteId, site.BeforePos, site.BeforeRot, site.BeforeFloor, site.BeforeParent, site.BeforeOutside)
                    : Gizmo.MakeMoveCommand(site.SiteId, site.AfterPos, site.AfterRot, site.AfterFloor, site.AfterParent, site.AfterOutside));
                break;

            case LevelMoveEdit level:
                ReplayLevelMove(level, undo);
                break;
        }
    }

    /// <summary>
    /// Undoes or redoes a session level building's move through the level editor's moves, following its key into the history and the gizmo's
    /// selection when the move crosses into another zone.
    /// </summary>
    void ReplayLevelMove(LevelMoveEdit level, bool undo)
    {
        if (player.LevelEditorPanel.Services?.Move is not { } moveLevel) return;

        string oldKey = level.Key;
        string? nextKey = undo
            ? moveLevel(oldKey, level.BeforePos, level.BeforeRot)
            : moveLevel(oldKey, level.AfterPos, level.AfterRot);
        if (nextKey is null) return;

        if (Gizmo.SelectedLevelKey == oldKey) Gizmo.UpdateSelectedLevelKey(nextKey);
        if (!string.Equals(oldKey, nextKey, StringComparison.Ordinal)) RemapLevelMoveKeys(oldKey, nextKey);
        level.Key = nextKey;
    }

    /// <summary>
    /// Sends the queue as one <see cref="PlaceBuildings"/> order (the level editor's own confirm while it builds) and leaves build mode.
    /// </summary>
    internal void BuildConfirm()
    {
        Gizmo.CommitNudge(this);
        if (player.LevelEditorPanel.LevelBuild)
        {
            player.LevelEditorPanel.LevelConfirm();
            WallLine = null;
            WallPieces.Clear();
            _undoStack.Clear();
            _redoStack.Clear();
            return;
        }

        if (BuildQueue.Count == 0) return;

        player.InterfaceSounds.Sound("Building_Confirm");
        var planned = BuildQueue.Select(q =>
            new PlannedBuilding(q.Building.Id, q.Position, q.Rotation, q.Floor, q.Parent, GhostBoundsSize(q.Building), q.Outside));
        player.Say(new PlaceBuildings([.. planned]) { Tick = player.Session.CommandTick });
        BuildQueue.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        SetBuildMode(false);
    }

    /// <summary>
    /// The pointer in build mode: <c>build</c> over the world while the ghost can stand, <c>invalidmove</c> while it cannot.
    /// </summary>
    internal string? BuildPointer() => !Active ? null
        : WallLine is not null ? WallPieces.Exists(p => p.Failure != PlacementFailure.None) ? "invalidmove" : "build"
        : Ghost is not { } g ? null : g.Failure == PlacementFailure.None ? "build" : "invalidmove";

    #endregion

    #region Window

    /// <summary>
    /// Fills the build screen's bindings: the categories, groups and members, the message panel, and the buttons' actions.
    /// </summary>
    internal void BindBuildScreen(UiBindings b)
    {
        void Enable(string name, string action)
        {
            b.Disabled.Remove(name);
            b.Actions[name] = action;
        }

        var categories = BuildCategories();
        var category = CurrentCategory();
        var groups = BuildGroups();
        var group = CurrentGroup();
        var building = CurrentBuilding();
        b.Lists["CategoriesList"] = [.. categories.Select(c => new UiListItem(c, ShownCategory(c)))];
        b.SelectedItems["CategoriesList"] = category is null ? -1 : categories.ToList().IndexOf(category);
        b.Lists["BuildingsList"] = [.. groups.Select(g => new UiListItem(g.Name, ShownGroup(g)))];
        b.SelectedItems["BuildingsList"] = group is null ? -1 : Math.Clamp(_buildGroup, 0, groups.Count - 1);
        b.Text["BuildingName"] = building is null ? "" : ShownText.Record(building.Id, building.Name);
        b.Text["DescriptionText"] = building is null || Services is null ? "" : Services.Description(building.Id);
        b.Properties["DescriptionText"] = new Dictionary<string, string>
        {
            ["WordWrap"] = "true", ["TextAlign"] = "Left Top",
            ["TextColour"] = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_EditBoxStrechEmpty"),
        };

        // The building's picture (docs/game/ui-screens.md "Building icons"): the game's saved one, else the renderer's drawing; the frame stays
        // empty while it loads.
        if (BuildingImage(building) is { } image) b.Properties["BuildingImage"] = image;
        else b.Hidden.Add("BuildingImage");

        b.Text["CommandsTextBox"] = player.LevelEditorPanel.LevelBuild ? player.LevelEditorPanel.LevelCommandsText() : BuildCommandsText();
        b.Properties["CommandsTextBox"] = new Dictionary<string, string>
        {
            ["WordWrap"] = "true", ["TextAlign"] = "Left Top", ["TextColour"] = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_GenericTextBox"),
        };

        b.Text["FloorText"] = Loc.Tr("Floor {1,num}", player.Floor?.Get() ?? 0);
        Enable("FloorArrowUp", "FloorArrowUp");
        Enable("FloorArrowDown", "FloorArrowDown");
        Enable("BuildButton", "BuildButton");
        Enable("ConfirmButton", "ConfirmButton");
        Enable("UndoButton", "UndoButton");
        if (BuildQueue.Count == 0)
        {
            b.Disabled.Add("ConfirmButton");
            b.Disabled.Add("UndoButton");
        }

        Enable("BuldingTypePrevButton", "BuldingTypePrevButton");
        Enable("BuldingTypeNextButton", "BuldingTypeNextButton");
        if (group is not { Members.Count: > 1 })
        {
            b.Disabled.Add("BuldingTypePrevButton");
            b.Disabled.Add("BuldingTypeNextButton");
        }

        // The failure the ghost has now, where the original puts its messages.
        b.Properties["MessagePanel"] = new Dictionary<string, string> { ["Visible"] = _buildMessage is null ? "false" : "true" };
    }

    /// <summary>
    /// The <c>BuildingImage</c> properties showing <paramref name="building"/>'s picture once it is on the GPU, null until then (or without one).
    /// </summary>
    Dictionary<string, string>? BuildingImage(BuildingBuildData? building)
    {
        if (building is null || Services is not { } host || player.UiTextures is not { } textures) return null;
        if (host.IconFile(building.Id) is { } file)
        {
            return textures.IconReady(file)
                ? new() { ["ImageTexture"] = Rendering.Ui.UiPainter.IconTexture(file), ["Caption"] = "" }
                : null;
        }

        string rendered = Rendering.Ui.UiPainter.RenderedBuildingIconTexture(building.Id);
        return textures.RenderedIconReady(rendered)
            ? new() { ["ImageTexture"] = rendered, ["ImageFlipV"] = "true", ["Caption"] = "" }
            : null;
    }

    /// <summary>
    /// The Commands box (<c>FUN_1404d7d90</c>, <b>Verified</b>, the key strings read from the exe's data): per line a label in the dark tag, a space
    /// and the value in the light tag, the lines joined by line breaks; the last reads "Press [Confirm] when finished". The texts are the original's,
    /// not Meitou's bindings (Space also places, Escape leaves build mode); the height and slope values also list Meitou's mouse controls.
    /// </summary>
    static string BuildCommandsText()
    {
        const string labelColour = "#140806", valueColour = "#afa68b";
        static string Row(string label, string value) => labelColour + Loc.Tr(label) + valueColour + " " + value;
        return string.Join('\n',
            Row("Place Building:", Loc.Tr("Left-Click")), Row("Clear Building:", Loc.Tr("Right-Click")),
            Row("Rotate:", Loc.Tr("{1} or {2} keys", "<>", ",.")), Row("Change Height:", Loc.Tr("{1} and {2}", "+ / Alt+↑", "- / Alt+↓")),
            Row("Change Slope:", Loc.Tr("{1} and {2}", "[ / Ctrl+↓", "] / Ctrl+↑")),
            Row("Undo:", Loc.Tr("Backspace")), Row("Cancel All:", Loc.Tr("Esc")),
            labelColour + Loc.Tr("Press") + " " + valueColour + "[" + Loc.Tr("Confirm") + "]" + labelColour + " " + Loc.Tr("when finished"));
    }

    /// <summary>
    /// The stats panel's lines, the failure message and the queue count, over the arranged window.
    /// </summary>
    internal void AddBuildContent(List<UiControl> controls)
    {
        if (Services is not { } host) return;

        AddSearchRow(controls);
        if (CurrentBuilding() is { } building)
        {
            var lines = BuildMenu.Stats(building, host.ShownName).Select(l => new PlayerInterface.HudLine(l.Label, l.Value)).ToList();
            if (SiteExpiry.ShowsBuildWarning(player, building))
            {
                lines.Add(new(Loc.Tr("Decay:"), Loc.Tr("{1,num} game hrs", SiteExpiry.DecayHours),
                    ValueColour: PlayerInterface.BadBrightColour, Tooltip: SiteExpiry.BuildTooltip()));
            }

            if (controls.FirstOrDefault(c => c.Name == "StatsPanel") is { } panel)
                player.AddLines(controls, "StatsPanel", lines, MathF.Max(14, panel.Bounds.Height / 11));
        }

        if (_buildMessage is { } message && controls.FirstOrDefault(c => c.Name == "MessagePanel") is { } messagePanel)
        {
            var messageStyle = new Dictionary<string, string>
            {
                ["FontName"] = "Kenshi_PaintedTextFont_Medium", ["TextAlign"] = "Left VCenter", ["TextColour"] = "1 0.45 0.38",
            };
            controls.Add(new("MessageText", "TextBox", messagePanel.Bounds, Loc.Tr(message), "", "Kenshi_TextboxStandardText", true,
                messageStyle, Vector4.Zero, Pickable: false, Clip: messagePanel.Clip));
        }
        else if (DecayWarning is { } decay && controls.FirstOrDefault(c => c.Name == "MessagePanel") is { } warnPanel)
        {
            var warnStyle = new Dictionary<string, string>
            {
                ["FontName"] = "Kenshi_PaintedTextFont_Medium", ["TextAlign"] = "Left VCenter", ["TextColour"] = "1 0.78 0.34",
            };
            controls.Add(new("MessageText", "TextBox", warnPanel.Bounds, decay, "", "Kenshi_TextboxStandardText", true,
                warnStyle, Vector4.Zero, Pickable: false, Clip: warnPanel.Clip));
        }

        if (BuildQueue.Count > 0 && controls.FirstOrDefault(c => c.Name == "ButtonPanel") is { } buttons)
        {
            var queueStyle = new Dictionary<string, string>
            {
                ["FontName"] = "Kenshi_StandardFont_Medium", ["TextAlign"] = "Right VCenter",
                ["TextColour"] = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_TextboxStandardText"),
            };
            controls.Add(new("QueueText", "TextBox", new(buttons.Bounds.X, buttons.Bounds.Y - 20, buttons.Bounds.Width, 18),
                $"{BuildQueue.Count} placed", "", "Kenshi_TextboxStandardText", true, queueStyle, Vector4.Zero, Pickable: false));
        }
    }

    /// <summary>
    /// A button or list of the window.
    /// </summary>
    internal void BuildAction(MyGuiEvent e)
    {
        if (BuildSearchBar.Owns(e))
        {
            SearchAction(e);
            return;
        }

        switch (e.Widget, e.Action)
        {
            case ("CategoriesList", "select"):
                _buildCategory = e.Text;
                BuildDiscarded = false;
                _buildGroup = 0;
                BuildMember = null;
                FollowChoiceInLists(category: false);
                break;
            case ("BuildingsList", "select"):
                // The level editor's tool drops its choice on a click on the chosen row; the player's build mode keeps it, as the original's list.
                if (player.LevelEditorPanel.LevelBuild && !BuildDiscarded && (int)e.Value == _buildGroup)
                {
                    player.LevelEditorPanel.DropPlacementChoice();
                    break;
                }

                _buildGroup = (int)e.Value;
                BuildDiscarded = false;
                BuildMember = null;
                _ghostLift = 0;
                break;
            case ("BuldingTypePrevButton", _):
                StepVariant(-1);
                break;
            case ("BuldingTypeNextButton", _):
                StepVariant(1);
                break;
            case ("ConfirmButton", _):
                BuildConfirm();
                break;
            case ("UndoButton", _):
                BuildUndo();
                break;
            case ("BuildButton", _):
                SetBuildMode(false);
                break;
            case ("FloorArrowUp", _):
                player.Floor?.Step(1);
                break;
            case ("FloorArrowDown", _):
                player.Floor?.Step(-1);
                break;
        }
    }

    /// <summary>
    /// An event of the search row; when it changed the filter, the chosen group stays chosen while the lists still show it (else the first group),
    /// and its member goes back to the default pick, the first that matches.
    /// </summary>
    void SearchAction(MyGuiEvent e)
    {
        string? kept = CurrentGroup()?.Name;
        if (!Search.Action(e)) return;

        _buildGroup = Math.Max(0, BuildGroups().ToList().FindIndex(g => g.Name == kept));
        BuildMember = null;
        _ghostLift = 0;
        FollowChoiceInLists(category: true);
    }

    /// <summary>
    /// The search row over the window's main panel (the layout's <c>MainPanel</c>, the lists and the building's details).
    /// </summary>
    void AddSearchRow(List<UiControl> controls)
    {
        if (controls.FirstOrDefault(c => c.Name == "MainPanel") is { } panel) Search.AddRow(controls, panel.Bounds);
    }

    #endregion

    #region Sites

    /// <summary>
    /// A right press on a site: when, where and which, for the quick order (build) given on release or the menu opened after the hold.
    /// </summary>
    (BuildingSnapshot Site, Vector2 At, long Since)? _sitePending;

    /// <summary>
    /// A machine (a storage, a rock, a town building's machine) the selection was sent to open (a quick right click, Inventory or Loot): its site
    /// id and the selection it opens as; it shows once the world opens it (<see cref="UpdateStorageOpening"/>), however long the walk takes.
    /// </summary>
    (string Id, BuildingSelection.SelectedBuilding Selection)? _storageOpening;

    /// <summary>
    /// The storage whose window shows the character's inventory beside it (opened by an order, not by selecting it).
    /// </summary>
    internal string? StorageWithInventory;

    /// <summary>
    /// The machine whose window the host closed and told the world to close (<see cref="CloseInWorld"/>), and the world's count of openings then
    /// (<see cref="Simulation.WorldSnapshot.ContainerOpenings"/>): that opening is not shown again until the world shows it closed, while one
    /// opened again after it is.
    /// </summary>
    (string Id, int Opening)? _closingStorage;

    /// <summary>
    /// The pick-cache of the ghost's collision box per building record (null: no readable box).
    /// </summary>
    readonly Dictionary<string, (Vector3 Min, Vector3 Max)?> _ghostBoxes = new(StringComparer.Ordinal);

    /// <summary>
    /// The site pick of the shared pick open (<see cref="WorldPicking.BeginShared"/>): its scope, pixel and answers (the piece hit and its wall),
    /// reused by the pointer's second look (the building hover after the right-click target).
    /// </summary>
    (int Scope, Vector2 Pixel, (BuildingSnapshot Site, float T)? Piece, (BuildingSnapshot Site, float T)? Wall) _sitePick;

    /// <summary>
    /// The nearest of the player's sites (and finished buildings) under a pixel, by a ray against each one's footprint prism (a sphere round its
    /// position without a footprint).
    /// </summary>
    internal BuildingSnapshot? PickSite(Vector2 pixel) => PickSiteAt(pixel)?.Site;

    /// <summary>
    /// <see cref="PickSite"/> with the distance along the ray: a short piece, connector or wedge answers as its wall (<see cref="WallOf"/>).
    /// </summary>
    internal (BuildingSnapshot Site, float T)? PickSiteAt(Vector2 pixel)
    {
        var piece = PickPieceAt(pixel);
        int scope = player.Picking.SharedScope;
        if (scope != 0 && _sitePick.Scope == scope && _sitePick.Pixel == pixel) return _sitePick.Wall;
        return piece is { } hit ? (WallOf(hit.Site), hit.T) : null;
    }

    /// <summary>
    /// <see cref="PickSiteAt"/> without the step to the wall: the short piece, connector or wedge itself, as the level editor's gizmo selects it
    /// (<b>Verified</b> in the original's level editor: a click on a wall's short piece opens the Transform window on that piece).
    /// </summary>
    internal (BuildingSnapshot Site, float T)? PickPieceAt(Vector2 pixel)
    {
        int scope = player.Picking.SharedScope;
        if (scope != 0 && _sitePick.Scope == scope && _sitePick.Pixel == pixel) return _sitePick.Piece;

        var result = FindSiteAt(pixel);
        if (scope != 0) _sitePick = (scope, pixel, result, result is { } hit ? (WallOf(hit.Site), hit.T) : null);
        return result;
    }

    /// <summary>
    /// <see cref="PickPieceAt"/> worked out.
    /// </summary>
    (BuildingSnapshot Site, float T)? FindSiteAt(Vector2 pixel)
    {
        if (Services is not { } host || player.Session.CurrentSnapshot.Buildings.Count == 0 || player.Ray(pixel) is not { } ray) return null;

        BuildingSnapshot? best = null;

        // Only what the ray meets before the ground counts, as in PickBuilding and the original's raycast (terrain ends the walk): a building's
        // hull and collision reach below the ground, and the part of the ray that has gone through the ground must not find them (the pointer
        // showed the hammer on bare ground beside a building). Terrain cut inside a building does not end it (PickReach).
        var (ground, terrain) = player.Picking.PickReach(ray.Origin, ray.Direction, float.MaxValue);
        float bestT = ground;
        var hits = new List<(BuildingSnapshot Site, float T)>();
        foreach (var site in player.Session.CurrentSnapshot.Buildings)
        {
            if (!player.Picking.RayNearSite(host, ray, site, ground, destroyed: false, out var bounds)) continue;

            // Not drawn above the viewed floor of an opened house, so not picked there, as a bed or a container (FurnitureUse).
            if (player.Furniture.SiteAboveViewedFloor(site)) continue;

            if (SiteRayT(host, ray, site, bounds, terrain) is not { } hit || hit >= ground) continue;

            // A site without rooms (furniture, a machine, a wall) behind a closed building, a shown wall or another wall is not picked; one inside
            // a closed building is (#3042).
            if (player.Picking.HasRooms?.Invoke(site.Id) != true && player.ObscuredOwn(ray, hit)) continue;

            hits.Add((site, hit));
            if (hit < bestT) (bestT, best) = (hit, site);
        }

        // A building placed inside the one hit first (its roof or walls, hidden in the interior view) is what the click means, when the view
        // shows that building's inside there.
        while (best is not null
            && hits.Where(h => StandsIn(h.Site, best) && !player.Hidden(ray, h.T)).OrderBy(h => h.T).FirstOrDefault() is { Site: not null } inside)
            (best, bestT) = inside;
        return best is null ? null : (best, bestT);
    }

    /// <summary>
    /// Where the ray meets a site: by its footprint's prism and collision, else its plot (a farm), else a 12-unit segment over its position; null
    /// for none, or an invisible sitting node without parts (no selectable geometry: the click is left to ground movement).
    /// </summary>
    float? SiteRayT(BuildServices host, (Vector3 Origin, Vector3 Direction) ray, BuildingSnapshot site,
        Simulation.Navigation.BuildingFootprint? bounds, float? terrain)
    {
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, PlacementCheck.YawOf(site.Rotation));

        // No selectable geometry: an invisible sitting node must leave the click to ground movement.
        bool invisible = bounds is null
            && player.Production.Machine(site.Id)?.Function is TownBuildings.ChairFunction or TownBuildings.ThroneFunction;
        if (invisible && host.Parts(site.Record).Count == 0) return null;

        // A tilted site's collision stands with its whole turn, as the original's shapes hang on the building's node: picked by it alone, the
        // upright prism around the footprint not holding it (#1334: a wall ramp placed at a slope).
        if (bounds is not null && WorldPicking.Tilted(site.Rotation)
            && player.Picking.TiltedBuildingRayT(ray, site.Record, site.Position, site.Rotation, site.Destroyed) is { } t)
            return t;

        return bounds is { } footprint
            ? player.Picking.BuildingRayT(ray, footprint.Place(site.Position, yaw), footprint.YMin, footprint.YMax, site.Record, site.Position,
                site.Position.Y, yaw, site.Destroyed)
            : host.Placement.Plot(site.Record) is { } plot
                ? WorldPicking.BareT(ray, plot, site.Position, yaw, terrain, built: site.Parent is not null)
                : WorldPicking.RaySegment(ray.Origin, ray.Direction, site.Position, site.Position + new Vector3(0, 16, 0), 12);
    }

    /// <summary>
    /// Whether <paramref name="child"/> was placed in <paramref name="building"/>: its parent is the site's id, or for a repaired level building (a
    /// bought town house) the level instance id, which is what furniture built in it names.
    /// </summary>
    static bool StandsIn(BuildingSnapshot child, BuildingSnapshot building) =>
        child.Parent is { } parent && (parent == building.Id || parent == building.LevelPlacement?.InstanceId);

    /// <summary>
    /// The wall an attached short piece, connector or wedge belongs to (its orders, name and materials are the wall's), else the site itself.
    /// </summary>
    internal BuildingSnapshot WallOf(BuildingSnapshot site)
    {
        for (int guard = 0; guard < 64 && site.WallParent is { } up
                && player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == up) is { } wall; guard++)
            site = wall;
        return site;
    }

    /// <summary>
    /// The distance at which a ray first enters a vertical prism over a convex polygon (the Y range grown a little), or null.
    /// </summary>
    internal static float? RayPrism(Vector3 origin, Vector3 direction, Vector2[] polygon, float yMin, float yMax)
    {
        float t0 = 0, t1 = float.MaxValue;
        // The slab in Y.
        if (MathF.Abs(direction.Y) < 1e-6f)
        {
            if (origin.Y < yMin || origin.Y > yMax) return null;
        }
        else
        {
            float a = (yMin - origin.Y) / direction.Y, c = (yMax - origin.Y) / direction.Y;
            t0 = MathF.Max(t0, MathF.Min(a, c));
            t1 = MathF.Min(t1, MathF.Max(a, c));
        }

        // The convex polygon in X/Z: clip the ray against each edge's half plane.
        float sign = PlacementCheck.Winding(polygon);
        for (int i = 0; i < polygon.Length; i++)
        {
            var p = polygon[i];
            var e = polygon[(i + 1) % polygon.Length] - p;
            // Outside distance of a point: d(t) = -sign * (e.x (z - p.y) - e.y (x - p.x)) / |e|; inside while <= 0.
            float length = e.Length();
            if (length < 1e-6f) continue;
            float d0 = -sign * (e.X * (origin.Z - p.Y) - e.Y * (origin.X - p.X)) / length;
            float slope = -sign * (e.X * direction.Z - e.Y * direction.X) / length;
            if (MathF.Abs(slope) < 1e-6f)
            {
                if (d0 > 0) return null;
                continue;
            }

            float t = -d0 / slope;
            if (slope > 0)
                t1 = MathF.Min(t1, t);
            else
                t0 = MathF.Max(t0, t);
        }
        return t0 <= t1 ? t0 : null;
    }

    /// <summary>
    /// The name of a site's building, the game's text (the code mods' menu target and the test channel get it): the player's own name for it
    /// when they gave one (RenameSite), else the record's.
    /// </summary>
    internal string SiteName(BuildingSnapshot site) =>
        site.CustomName ?? (site.LevelPlacement is not null ? site.Name : RecordName(site));

    /// <summary>
    /// The build menu's name of the site's record; the record id without one.
    /// </summary>
    string RecordName(BuildingSnapshot site) => Services?.Menu.Catalog.FirstOrDefault(b => b.Id == site.Record)?.Name ?? site.Record;

    /// <summary>
    /// <see cref="SiteName"/> as shown, for the menu's title and the panels: a building's record name as the mods' text sources show it; a town
    /// building's name as its record's when it is that, else as a name of its own (a place); the player's own name as typed.
    /// </summary>
    internal string ShownSiteName(BuildingSnapshot site) =>
        site.CustomName ?? (site.LevelPlacement is not null
            ? player.ShownName("place", site.Record, site.Name)
            : ShownText.Record(site.Record, SiteName(site)));

    /// <summary>
    /// Build category <paramref name="category"/> as the list shows it: the <c>building category</c> text of the first building of the catalog
    /// that has it, as the mods' text sources show it.
    /// </summary>
    internal string ShownCategory(string category) =>
        ShownText.Any && Services?.Menu.FirstOfCategory(category) is { } first
            ? ShownText.Record(first, category, BuildingBuildData.CategoryField)
            : category;

    /// <summary>
    /// Build group <paramref name="group"/>'s name as the list shows it: its default member's name, or that member's <c>building group</c> text,
    /// as the mods' text sources show it.
    /// </summary>
    internal static string ShownGroup(BuildGroup group) =>
        !ShownText.Any ? group.Name
            : group.Name == group.Default.Name ? ShownText.Record(group.Default.Id, group.Name)
            : ShownText.Record(group.Default.Id, group.Name, BuildingBuildData.GroupField);

    /// <summary>
    /// A group member's name as the window shows it when the arrows reach it.
    /// </summary>
    static string ShownMember(BuildingBuildData member) => ShownText.Record(member.Id, member.Name);

    /// <summary>
    /// The verbs the selection has for a site (the original's building branch, docs/game/ui-input.md "Context menu verbs"): Build (2) for an
    /// unfinished one (the quick order); finished, a machine's Use (87) or an automatic machine's Auto-Haul (152), a storage's Auto-Haul (124, the
    /// "Hauling to" job) and Inventory (26), any other machine's Inventory when it has one, a turret's Man Turret (146); Dismantle (96); Meitou's Cancel for a site nothing
    /// has been delivered to and the building panel's door buttons. Repair (95) shares construction work; town ruins start rebuilding only on an
    /// explicit order.
    /// </summary>
    internal List<(string Caption, Action Give)> SiteVerbs(BuildingSnapshot site)
    {
        var verbs = new List<(string, Action)>();
        var selection = player.SelectedIds();
        if (selection.Count == 0) return verbs;
        // Build is offered on any standing unfinished building, whoever owns it (FUN_1407a6bc0, ui-input.md); Repair is offered to the owner and
        // tactical allies (permanent allies or coalition mates); the other verbs are the owner's.
        bool own = site.Owner == player.Viewer.Faction;
        bool canRepair = own || Ui.DiplomacySection.CanRepair(player.Session.CurrentSnapshot, site.Owner);
        if (canRepair && (site.Destroyed || site.Complete && site.NeedsWork)) verbs.Add(("Repair", () => OrderConstruction(site, selection)));
        else if (!site.Complete && !site.Destroyed) verbs.Add(("Build", () => OrderConstruction(site, selection)));
        player.Production.AddMachineVerb(verbs, site, selection);
        if (site.Complete && player.Production.Machine(site.Id) is { } machine) AddMachineVerbs(verbs, site, selection, machine, own);

        if (own && site.LevelPlacement is null && !site.TownBuilt)
            verbs.Add(("Dismantle", () => player.Say(new DismantleOrder(selection, site.Id) { Tick = player.Session.CommandTick })));
        if (own && site.LevelPlacement is null && !site.TownBuilt && !site.Complete && site.Progress <= 0 && site.Materials.All(m => m.Delivered <= 0))
            verbs.Add(("Cancel Construction", () => player.Say(new CancelSite(site.Id) { Tick = player.Session.CommandTick })));
        if (own) AddDoorVerbs(verbs, site);
        var target = new UiMenuTarget(UiMenuTargetKind.Building, SiteName(site), site.Position) { Id = site.Id, Record = site.Record };
        verbs.AddRange(player.ModTargetVerbs(target));
        return verbs;
    }

    /// <summary>
    /// A finished machine's verbs: a player shop counter's Trade, a storage's Auto-Haul and Inventory, any other machine's Inventory when it has an
    /// inventory, a corpse machine's Corpse Disposal, a turret's Man Turret. Auto-Haul only on a function 2 storage: the menu (<c>FUN_1407a6bc0</c>)
    /// adds 124 for a building with the vfunc <c>0x2f8</c> cast and no production part (vfunc <c>0x3b0</c>), 152 or 87 for one with it; Shift's
    /// Inventory (26) becomes Hauling to (124) on every building with the cast, production buildings included (the dispatch <c>FUN_1407fa650</c>,
    /// <b>Verified</b>, decompile).
    /// </summary>
    void AddMachineVerbs(List<(string, Action)> verbs, BuildingSnapshot site, IReadOnlyList<CharacterId> selection,
        Simulation.Production.MachineSnapshot machine, bool own)
    {
        if (IsPlayerShopCounter(site))
        {
            verbs.Add(("Trade", () => OpenShopCounter(site)));
            if (own && selection.Count > 0)
            {
                verbs.Add(("Man Counter", () => player.Say(player.SlowModifier
                    ? (SimCommand)new Simulation.Production.AddJob(selection, Data.Gameplay.Ai.TaskType.OperateMachinery, site.Id)
                        { Tick = player.Session.CommandTick }
                    : new Simulation.Production.OperateOrder(selection, site.Id) { Tick = player.Session.CommandTick })));
            }
        }

        if (machine.IsStorageBuilding || machine.Furnace is not null)
            // Order 124: one haul trip, with Shift the Hauling to job (FUN_1407fa650; FurnaceBuilding inherits StorageBuilding so vfunc 0x2f8 holds).
            verbs.Add(("Auto-Haul", () => player.Say(player.SlowModifier
                ? (SimCommand)new Simulation.Production.AddJob(selection, Data.Gameplay.Ai.TaskType.OperateStorage, site.Id)
                    { Tick = player.Session.CommandTick }
                : new Simulation.Production.OperateOrder(selection, site.Id) { Tick = player.Session.CommandTick })));

        // A storage, item furnace or any other machine with an inventory (its inputs, output or storage grid: a mine, farm, well, refinery,
        // crafting or research bench, fuel generator or rain collector) has Inventory (26), after its Use, as FUN_1407a6bc0 adds 26 to every
        // building with an inventory (Verified, #1456); a research cost is paid from the benches' inventories only (#1342).
        if (machine.IsStorage || machine.Furnace is not null || HasInventory(machine))
            verbs.Add(("Inventory", () => InventoryVerb(site, selection, machine)));

        // A corpse machine (function 11) offers Corpse Disposal (136).
        if (own && machine.Function == TownBuildings.CorpseDisposalFunction)
            verbs.Add(("Corpse Disposal", () => player.Production.DisposeCorpse(selection, site.Id)));
        if (machine.Function == ObjectRanges.TurretFunction)
            verbs.Add(("Man Turret", () => player.Say(player.SlowModifier
                ? (SimCommand)new Simulation.Production.AddJob(selection, Data.Gameplay.Ai.TaskType.UseTurret, site.Id)
                    { Tick = player.Session.CommandTick }
                : new Simulation.Production.UseTurretOrder(selection, site.Id) { Tick = player.Session.CommandTick })));
    }

    /// <summary>
    /// Whether a machine has an inventory the Inventory (26) row opens: input sections, an output section, a storage grid or a crafting bench's
    /// output (a cooking stove has no inputs; a wind generator, battery, light, turret or training dummy has none).
    /// </summary>
    internal static bool HasInventory(Simulation.Production.MachineSnapshot machine) =>
        machine.Inputs.Count > 0 || machine.Output is not null || machine.HasStorage
        || machine.Function == CraftBench.CraftingFunction;

    /// <summary>
    /// The Inventory (26) row: opens the machine's inventory; with Shift the dispatch (<c>FUN_1407fa650</c>, <b>Verified</b>) turns it into the
    /// Hauling to job (124) on a building of the StorageBuilding cast (a function 2 storage, an item furnace or a production building such as a
    /// farm, whose job fills its inputs), and gives no order on any other (it rebuilds the menu).
    /// </summary>
    void InventoryVerb(BuildingSnapshot site, IReadOnlyList<CharacterId> selection, Simulation.Production.MachineSnapshot machine)
    {
        if (!player.SlowModifier)
        {
            OpenStorage(site);
            return;
        }

        if (!machine.IsProductionBuilding && !machine.IsStorageBuilding && machine.Furnace is null) return;

        const Data.Gameplay.Ai.TaskType hauling = Data.Gameplay.Ai.TaskType.OperateStorage;
        player.Say(new Simulation.Production.AddJob(selection, hauling, site.Id) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// The rows of the code mods' job offers for a site (docs/modding.md "Mod jobs"), shown after its verbs (<see cref="ContextMenuWindow.Menu"/>):
    /// on a finished building, each offer that names the building's record, is for its owner (the player's faction unless the offer takes any,
    /// <see cref="Simulation.Production.ModJobOffer.Owners"/>) and is for one of the selected characters;
    /// choosing it gives the selection that job there, Shift or not. The simulation tests the building and each character again as it applies
    /// the command (<see cref="Simulation.Production.AddJob"/>).
    /// </summary>
    internal List<(string Caption, Action Give)> OfferedJobs(BuildingSnapshot site)
    {
        var rows = new List<(string, Action)>();
        if (!site.Complete) return rows;

        int faction = player.Viewer.Faction;
        var selected = player.Selected();
        var selection = player.SelectedIds();
        foreach (var offer in JobOffers())
        {
            if (!offer.On(site.Record) || !offer.OwnedBy(site.Owner, faction) || !selected.Any(c => offer.Takes(c.Animal))) continue;

            rows.Add((offer.Caption, () => GiveOffered(selection, offer, site)));
        }

        return rows;
    }

    /// <summary>
    /// Sends the command that gives the selection an offered job on a site (<see cref="OfferedJobs"/>).
    /// </summary>
    void GiveOffered(IReadOnlyList<CharacterId> selection, Simulation.Production.ModJobOffer offer, BuildingSnapshot site) =>
        player.Say(new Simulation.Production.AddJob(selection, offer.Type, site.Id) { Tick = player.Session.CommandTick });

    /// <summary>
    /// The code mods' job offers in registration order (docs/modding.md "Mod jobs"); none without mods.
    /// </summary>
    IReadOnlyList<Simulation.Production.ModJobOffer> JobOffers()
    {
        return player.ModExtensions?.Invoke()?.JobOffers ?? [];
    }

    /// <summary>
    /// A finished building's doors: the door panel's open/close and lock buttons, for all its doors at once (docs/simulation.md "Cages, beds and
    /// locks").
    /// </summary>
    void AddDoorVerbs(List<(string, Action)> verbs, BuildingSnapshot site)
    {
        var doors = player.Session.CurrentSnapshot.Doors.Where(d => d.Key.Building == site.Id).Select(d => d.Value).ToList();
        if (site.Complete && doors.Count > 0)
        {
            bool open = doors.Any(d => d.Motion == Simulation.Locks.DoorMotion.Open);
            verbs.Add((open ? "Close Doors" : "Open Doors",
                () => player.Say(new Simulation.Locks.ToggleDoorsOrder(site.Id) { Tick = player.Session.CommandTick })));
            // The Security button's sound (FUN_140547060): Build_Lock is the state being left.
            bool locked = doors.All(d => d.WantsLock);
            verbs.Add((locked ? "Unlock Doors" : "Lock Doors", () =>
            {
                player.InterfaceSounds.Sound("Building_Lock_Unlock", "Build_Lock", locked ? "Lock_Building" : "Unlock_Building");
                player.Say(new Simulation.Locks.ToggleDoorLocksOrder(site.Id) { Tick = player.Session.CommandTick });
            }
            ));
        }
    }

    /// <summary>
    /// Orders the selection to build (or repair) the site; with the slow modifier it also adds the matching job.
    /// </summary>
    void OrderConstruction(BuildingSnapshot site, IReadOnlyList<CharacterId> selection)
    {
        player.Say(new BuildOrder(selection, site.Id) { Tick = player.Session.CommandTick });
        if (player.SlowModifier)
        {
            var type = site.Destroyed || site.Complete ? Data.Gameplay.Ai.TaskType.Repair : Data.Gameplay.Ai.TaskType.Build;
            player.Say(new Simulation.Production.AddJob(selection, type, site.Id) { Tick = player.Session.CommandTick });
        }
    }

    /// <summary>
    /// A right press on a site: on a player-owned shop counter it opens the trade menu on quick release (or the context menu when held with
    /// characters selected); on any other site with characters selected, a quick release gives its order and holding opens the menu (true: taken).
    /// </summary>
    internal bool SitePress(Vector2 p)
    {
        if (PickSite(p) is not { } site) return false;
        if (IsPlayerShopCounter(site))
        {
            _sitePending = (site, p, System.Diagnostics.Stopwatch.GetTimestamp());
            return true;
        }

        if (player.SelectedIds().Count == 0) return false;
        // A finished plain building does not take the click when its interior is open (so holding right-click on its floor steers instead of
        // opening the building's context menu) or when a container, an item, a door or a character is under the cursor (a chest inside a house).
        if (!SiteIsObject(site) && (SomethingInsideAt(p) || player.Furniture.FloorHidden?.Invoke(site.Id, int.MinValue, false) == false))
            return false;
        // With Shift a storage takes a job even without verbs.
        bool shiftStorage = player.SlowModifier && site.Complete && player.Production.Machine(site.Id) is { IsStorage: true };
        if (SiteVerbs(site).Count == 0 && OfferedJobs(site).Count == 0 && !shiftStorage) return false;
        _sitePending = (site, p, System.Diagnostics.Stopwatch.GetTimestamp());
        return true;
    }

    /// <summary>
    /// The right button let go: a press on a site released before the menu opened gives the quick order (Trade on a player shop counter; Build;
    /// Operate a finished machine). With Shift a finished machine or storage is added to the selection's job lists instead (the original's
    /// Perma-Jobs: Operating machine, Hauling to; on an unfinished site, Engineer).
    /// </summary>
    internal void SiteRelease()
    {
        if (_sitePending is not { } pending) return;
        _sitePending = null;
        if (IsPlayerShopCounter(pending.Site))
        {
            if (player.SlowModifier && pending.Site.Complete && pending.Site.Owner == player.Viewer.Faction && player.SelectedIds().Count > 0)
            {
                player.Say(new Simulation.Production.AddJob(player.SelectedIds(), Data.Gameplay.Ai.TaskType.OperateMachinery, pending.Site.Id)
                {
                    Tick = player.Session.CommandTick,
                });
                return;
            }

            OpenShopCounter(pending.Site);
            return;
        }

        if (player.SlowModifier && pending.Site.Complete && player.Production.Machine(pending.Site.Id) is { } job
            && (job.Operable || job.IsStorageBuilding || job.Furnace is not null
                || job.Function is ObjectRanges.TurretFunction or MachineData.TrainingFunction
                    or TownBuildings.ChairFunction or TownBuildings.ThroneFunction or TownBuildings.CorpseDisposalFunction))
        {
            // A turret: 146 USE_TURRET, which becomes the job 234 Turret guard (PermaJobs); a corpse machine: 136, the job 137 and its finder 138.
            var type = job.Function == ObjectRanges.TurretFunction ? Data.Gameplay.Ai.TaskType.UseTurret
                : job.Function == TownBuildings.CorpseDisposalFunction ? Data.Gameplay.Ai.TaskType.FeedCorpseIntoMachine
                : job.Function == MachineData.TrainingFunction ? Data.Gameplay.Ai.TaskType.UseTrainingDummy
                : job.Function is TownBuildings.ChairFunction or TownBuildings.ThroneFunction ? Data.Gameplay.Ai.TaskType.OperateMachinery
                : job.Operable ? (job.IsAutomatic ? Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery : Data.Gameplay.Ai.TaskType.OperateMachinery)
                : Data.Gameplay.Ai.TaskType.OperateStorage;
            player.Say(new Simulation.Production.AddJob(player.SelectedIds(), type, pending.Site.Id) { Tick = player.Session.CommandTick });
            return;
        }

        // With Shift the Build order becomes the Engineer job (125), which builds any unfinished site.
        if (QuickConstruction(pending.Site)) OrderConstruction(pending.Site, player.SelectedIds());
        else if (player.Production.Machine(pending.Site.Id) is { Function: TownBuildings.CorpseDisposalFunction })
        {
            // the original's order 136 FEED_CORPSE_INTO_MACHINE for every selected character (FUN_1407fc6e0 → FUN_1407fa650 with 0)
            var dispose = new Simulation.Production.DisposeCorpseOrder(player.SelectedIds(), pending.Site.Id)
            {
                Tick = player.Session.CommandTick, Clicked = true,
            };
            player.Say(dispose);
        }
        else if (player.Production.Machine(pending.Site.Id) is { Operable: true }
            or { Function: MachineData.TrainingFunction or TownBuildings.ChairFunction or TownBuildings.ThroneFunction })
        {
            var operate = new Simulation.Production.OperateOrder(player.SelectedIds(), pending.Site.Id)
            {
                Tick = player.Session.CommandTick, Clicked = true,
            };
            player.Say(operate);
        }
        else if (player.Production.Machine(pending.Site.Id) is { Function: ObjectRanges.TurretFunction })
        {
            // the original's order 146 USE_TURRET
            var turret = new Simulation.Production.UseTurretOrder(player.SelectedIds(), pending.Site.Id)
            {
                Tick = player.Session.CommandTick, Clicked = true,
            };
            player.Say(turret);
        }
        else if (player.Production.Machine(pending.Site.Id) is { IsStorage: true } or { Function: MachineData.ItemFurnaceFunction })
            OpenStorage(pending.Site);
        else if (!SiteIsObject(pending.Site) && player.Ray(pending.At) is { } ray && player.Picking.MoveHit(ray.Origin, ray.Direction) is { } hit)
        {
            // A finished plain building's quick right click is a move to the point under the cursor (the original: order 29 MOVE_CUS_ORDERED).
            // The original's target is the cursor's hit on the building, at the hit's height (Observed, harness: four clicks on the Hub's bar
            // gave four points on its walls), which the path's goal snap puts on the floor inside or the ground outside; a pick that went on
            // through the roof or wall to the terrain beyond takes that point instead, so the character goes in
            // rather than to the ground behind. A building floor the pick found (a site with an interior, the hidden roof above it nearer) stays:
            // the terrain under the roof hit lay below the floor. "Beyond" is measured across the ground: the foot of a wall's face the pick
            // stopped at lies short of the wall, though lower.
            float distance = Vector3.Distance(ray.Origin, hit);
            bool throughBuilding = player.Picking.BuildingMoveHit?.Invoke(ray.Origin, ray.Direction, distance + 1) is null;
            if (throughBuilding && PickSiteAt(pending.At) is { } at && at.Site.Id == pending.Site.Id
                && FlatDistance(ray.Origin, ray.Origin + ray.Direction * at.T) + 1 < FlatDistance(ray.Origin, hit))
            {
                var p = ray.Origin + ray.Direction * at.T;
                hit = new Vector3(p.X, player.Ground(p.X, p.Z), p.Z);
            }
            player.Move(hit, player.SlowModifier);
            player.MoveMarker.PlaceMarker(hit);
        }
    }

    /// <summary>
    /// A finished storage or furnace of the player's: the selection walks to it, and on arrival its window opens with the character's inventory
    /// beside it (the original's order 26, LOOT_TARGET, pointer search). A left click on a storage shows its window alone.
    /// </summary>
    void OpenStorage(BuildingSnapshot site) => OpenMachineWindow(site.Id, player.BuildingSelection.SiteBuilding(site));

    /// <summary>
    /// The nearest selected character who may walks to the machine of site <paramref name="id"/> on the loot order (26,
    /// <see cref="Simulation.Items.OpenContainerOrder"/>) and stands there while its window is open, as at a container; once the world opens it, its
    /// window shows with the character's inventory beside it and <paramref name="selection"/> becomes the selected building.
    /// </summary>
    internal void OpenMachineWindow(string id, BuildingSelection.SelectedBuilding selection)
    {
        player.Say(new Simulation.Items.OpenContainerOrder([], id) { Tick = player.Session.CommandTick });
        _storageOpening = (id, selection);
    }

    /// <summary>
    /// The machine <paramref name="site"/> the world opened by the loot order (26) closes in the world too
    /// (<see cref="Simulation.Items.CloseContainer"/>), which ends its opener's stand; the host does not show that opening again.
    /// </summary>
    internal void CloseInWorld(string site)
    {
        player.Say(new Simulation.Items.CloseContainer { Tick = player.Session.CommandTick });
        _closingStorage = (site, player.Session.CurrentSnapshot.ContainerOpenings);
    }

    /// <summary>
    /// Once a frame: the machine the world has opened (<see cref="Simulation.WorldSnapshot.OpenContainer"/>) shows its window beside its opener's
    /// inventory. A pending order is dropped once its machine is gone or another opens; a town machine's waits, as the order itself makes a bench's
    /// (<c>ProductionSystem.OrderedMachineSite</c>).
    /// </summary>
    void UpdateStorageOpening()
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (_closingStorage is { } closing && (snapshot.OpenContainer != closing.Id || snapshot.ContainerOpenings != closing.Opening))
            _closingStorage = null;

        if (_storageOpening is { } pending && !Simulation.Production.ProductionSystem.IsTownWork(pending.Id)
            && player.Production.Machine(pending.Id) is null)
            _storageOpening = null;
        if (StorageWithInventory is not null && snapshot.OpenContainer != StorageWithInventory) StorageWithInventory = null;

        if (snapshot.OpenContainer is not { } open || snapshot.ContainerOpener.IsNone) return;
        if (open == StorageWithInventory || open == _closingStorage?.Id || player.Production.Machine(open) is not { IsContainer: false }) return;

        ShowOpenedMachine(snapshot, open);
    }

    /// <summary>
    /// The machine <paramref name="open"/> the world opened shows its window with the inventory beside it, selected as the building its order named
    /// (else as the building itself). One with no building to select (a mod's order on a rock or a town machine) is closed again, so its opener is
    /// not held by a window nobody sees.
    /// </summary>
    void ShowOpenedMachine(Simulation.WorldSnapshot snapshot, string open)
    {
        BuildingSelection.SelectedBuilding? selection = _storageOpening is { } pending && pending.Id == open
            ? pending.Selection
            : snapshot.Buildings.FirstOrDefault(b => b.Id == open) is { } site ? player.BuildingSelection.SiteBuilding(site) : null;
        _storageOpening = null;
        if (selection is null)
        {
            CloseInWorld(open);
            return;
        }

        // A window shown alone (a left click) or closed by the player opens again through SyncMachineScreens, with the inventory beside it, as when
        // the order opens both.
        if (player.Production.ShownMachine == open) player.Production.ShownMachine = null;
        if (player.Production.ClosedMachine == open) player.Production.ClosedMachine = null;
        StorageWithInventory = open;
        player.BuildingSelection.SetBuilding(selection);
    }

    /// <summary>
    /// Once a frame: a site press held long enough opens its menu. When <paramref name="now"/> is true, opens any pending site menu immediately.
    /// </summary>
    internal void UpdateSite(bool now = false)
    {
        if (_sitePending is not { } pending) return;
        if (!now && System.Diagnostics.Stopwatch.GetElapsedTime(pending.Since).TotalSeconds < ContextMenuWindow.ContextHoldSeconds) return;

        _sitePending = null;
        if (player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == pending.Site.Id) is not { } site) return;
        player.ContextMenuWindow.OpenMenu = player.ContextMenuWindow.Menu(ShownSiteName(site), pending.At, SiteVerbs(site), OfferedJobs(site));
    }

    /// <summary>
    /// Whether <paramref name="site"/> is a completed, standing indoor shop counter owned by a human faction with player shops enabled (the
    /// counters <see cref="Simulation.Trading.Exchange"/> opens a trade and management menu for, in singleplayer and multiplayer).
    /// </summary>
    internal bool IsPlayerShopCounter(BuildingSnapshot site)
    {
        var snapshot = player.Session.CurrentSnapshot;
        return !snapshot.Viewer.NoPlayerShops && IsHumanFaction(snapshot, site.Owner) && ShopCounterParent(site) is not null;
    }

    /// <summary>
    /// The parent of a complete, standing shop counter with storage. Disabling player trade leaves shop signs available.
    /// </summary>
    internal string? ShopCounterParent(BuildingSnapshot site)
    {
        if (!site.Complete || site.Destroyed || site.Parent is null || site.Owner < 0) return null;
        if (player.Production.Machine(site.Id) is not { Function: TownBuildings.ShopFunction, HasStorage: true }) return null;

        return site.Parent;
    }

    /// <summary>
    /// Whether faction index <paramref name="faction"/> is one of the world's human factions.
    /// </summary>
    static bool IsHumanFaction(WorldSnapshot snapshot, int faction)
    {
        for (int i = 0; i < snapshot.HumanFactions.Count; i++)
            if (snapshot.HumanFactions[i].Index == faction) return true;

        return false;
    }

    /// <summary>
    /// Opens the multiplayer trade window for player-owned shop counter <paramref name="site"/>.
    /// </summary>
    void OpenShopCounter(BuildingSnapshot site) => player.Exchange.Open(-1, site.Id);

    /// <summary>
    /// A site the quick Build order and the hammer pointer apply to: unfinished, except a purchased town ruin (level or town-built), which needs
    /// the held menu's Repair until reconstruction starts.
    /// </summary>
    static bool QuickConstruction(BuildingSnapshot site) => site.NeedsWork && !((site.LevelPlacement is not null || site.TownBuilt) && site.Destroyed);

    /// <summary>
    /// Whether a site is an object to act on, not a plain building: an unfinished one, a player-owned shop counter, or a finished machine, storage,
    /// furnace or turret. The original's pointer is the hammer (<c>build</c>) only for an unfinished building; a finished plain building is the
    /// arrow, and its quick order is a move (docs/game/ui-input.md "Building hover and click").
    /// </summary>
    internal bool SiteIsObject(BuildingSnapshot site) =>
        QuickConstruction(site)
        || IsPlayerShopCounter(site)
        || player.Production.Machine(site.Id) is { Operable: true } or { IsStorage: true }
            or { Function: MachineData.ItemFurnaceFunction or MachineData.TrainingFunction or TownBuildings.ChairFunction
                or TownBuildings.ThroneFunction or ObjectRanges.TurretFunction };

    /// <summary>
    /// The pointer over a site: <c>talk</c> over a player-owned shop counter (with or without a selection), else with characters selected
    /// <c>build</c> while unfinished (the original's pointer mode 0xb), <c>search</c> over a storage, else the class's slot 130 pointer
    /// (docs/game/ui-input.md, its table): <c>mine</c> over a machine of function 1 or 27, <c>use</c> over other machines, a furnace or a turret;
    /// none over a plain building.
    /// </summary>
    internal string? SitePointer(Vector2 p)
    {
        if (PickSite(p) is not { } site) return null;
        if (IsPlayerShopCounter(site)) return "talk";
        if (player.SelectedIds().Count == 0) return null;
        if (QuickConstruction(site)) return "build";
        if (player.Production.Machine(site.Id) is not { } m || !SiteIsObject(site)) return null;
        if (m.IsStorage) return "search";   // a finished storage: the original's pointer for opening it
        return m.Function is MachineData.MineFunction or MachineData.NaturalMineFunction ? "mine" : "use";
    }

    /// <summary>
    /// Something more specific than a building lies under the pixel: a character, an item on the ground, a container, a door or a resource rock. A
    /// plain building gives way to it.
    /// </summary>
    bool SomethingInsideAt(Vector2 p) =>
        player.Picking.PickWhere(p, _ => true) is not null
        || player.GroundItemPicks.PickGroundItem(p) is not null
        || player.Furniture.PickContainer(p) is not null
        || player.Furniture.PickDoor(p) is not null
        || player.Furniture.PickRock(p) is not null
        || player.Furniture.PickBed(p) is not null
        || player.Furniture.PickDummyAt(p) is not null
        || player.Furniture.PickSeat(p) is not null;

    /// <summary>
    /// The resource popup over a mine's, well's or farm's ghost (docs/game/buildings-production.md "Placement", <c>FUN_1404d9ea0</c>): the resource
    /// with its value, and for a farm the crop yield and the environment, each value red to green. Drawn as a floating tooltip with its bottom
    /// centred over the top of the ghost's collision box (the original's popup sits above the box's projected top; its exact x is an engine choice).
    /// </summary>
    internal void AddBuildReadout(List<UiControl> controls)
    {
        if (!Active || Services is not { } host || Ghost is not { } g || !player.CanMeasureUiText) return;
        if (host.Placement.Readout(g.Building.Id, g.Position) is not { } readout) return;

        // The original's label is the resource's name and a colon (FUN_140a0c300's names), the value int(v x 100) and "%", coloured (1 - v, v, 0).
        string name = readout.Resource switch
        {
            ResourceField.IronResource => "Iron",
            ResourceField.StoneResource => "Stone",
            ResourceField.CopperResource => "Copper",
            ResourceField.CarbonResource => "Carbon",
            MachineData.WaterResource => "Water",
            _ => "Fertility",
        };
        static string Percent(float v) => ((int)(v * 100)).ToString(CultureInfo.InvariantCulture) + "%";
        static string Colour(float v)
        {
            float c = Math.Clamp(v, 0, 1);
            return string.Create(CultureInfo.InvariantCulture, $"{1 - c:0.###} {c:0.###} 0");
        }
        var lines = new List<TooltipLine> { new(Loc.Tr(name) + ":", Percent(readout.Value)) };
        var colours = new List<string?> { Colour(readout.Value) };
        if (readout.CropYield is { } crop)
        {
            lines.Add(new("Crop yield:", Percent(crop)));
            colours.Add(Colour(crop));
            // Indoors the environment is "-" in the default colour; else its names in the crop yield's colour.
            bool indoor = readout.Environment is not { Count: > 0 };
            lines.Add(new("Environment:", indoor ? "-" : string.Join(", ", readout.Environment!.Select(Loc.Tr))));
            colours.Add(indoor ? null : Colour(crop));
        }

        if (GhostTop(host, g.Building.Id, g.Position, g.Rotation) is not { } top) return;
        float minimum = player.TitleOpen ? 0 : player.StandardPixels;
        var width = UiTooltips.Arrange(lines, TooltipKind.Floating, player.Width, player.Height, top, null,
            (text, wrap) => player.MeasureUiText(TooltipRuntime.TooltipFont, text, wrap, minimum) is { } s
                ? new(s.Width, s.Height) : default, player.InterfaceScale).Panel.Width;
        var anchor = top with { X = top.X + width / 2 };
        player.TooltipRuntime.PlaceTooltip(controls, lines, TooltipKind.Floating, null, "build-readout", anchor, colours);
    }

    /// <summary>
    /// The pixel at the middle top of the ghost's collision box (its corners projected: their mean x, their highest y); null without a box or behind
    /// the camera.
    /// </summary>
    Vector2? GhostTop(BuildServices host, string record, Vector3 position, Quaternion rotation)
    {
        if (!_ghostBoxes.TryGetValue(record, out var box))
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (var (vertices, _) in host.Placement.CollisionMesh(record, false))
                foreach (var v in vertices) (min, max) = (Vector3.Min(min, v), Vector3.Max(max, v));
            _ghostBoxes[record] = box = min.X <= max.X ? (min, max) : null;
        }
        var (lo, hi) = box ?? (new Vector3(-4, 0, -4), new Vector3(4, 8, 4));
        float left = float.MaxValue, right = float.MinValue, top = float.MaxValue;
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z);
            if (player.Project(position + Vector3.Transform(corner, rotation)) is not { } p) return null;
            (left, right, top) = (MathF.Min(left, p.X), MathF.Max(right, p.X), MathF.Min(top, p.Y));
        }
        return new((left + right) / 2, top);
    }

    #endregion
}
