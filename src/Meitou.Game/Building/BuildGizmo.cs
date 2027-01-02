using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// Which translation axis of the build gizmo is hovered or dragged.
/// </summary>
internal enum GizmoAxis
{
    /// <summary>
    /// No axis active.
    /// </summary>
    None,

    /// <summary>
    /// Grid +X axis (red).
    /// </summary>
    X,

    /// <summary>
    /// World +Y axis (green, vertical).
    /// </summary>
    Y,

    /// <summary>
    /// Grid +Z axis (blue).
    /// </summary>
    Z,

    /// <summary>
    /// Horizontal X/Z plane handle (center dot: moves freely along X and Z while keeping Y locked).
    /// </summary>
    XZ,

    /// <summary>
    /// Horizontal rotation ring (brass in Move mode, green in Rotate mode): turns the target about +Y, following the cursor round its pivot.
    /// </summary>
    Yaw,

    /// <summary>
    /// Forward/back tilt rotation ring (red, Level Editor Rotate mode): turns the target about world +X.
    /// </summary>
    Pitch,

    /// <summary>
    /// Side-to-side roll rotation ring (blue, Level Editor Rotate mode): turns the target about world +Z.
    /// </summary>
    Roll,
}

/// <summary>
/// Interactive 3D translation and rotation gizmo, precision mode, and direct deletion state for Meitou build mode and the Level Editor's Buildings
/// tool: lets the player select any queued ghost or already-placed furniture piece (and in the Level Editor, any placed player building or
/// session-placed level building), drag it along X/Y/Z with optional precision and grid snapping, rotate it about Y (or all three X/Y/Z axes in the
/// Level Editor's Rotate mode), or remove it via its floating delete button.
/// </summary>
internal sealed class BuildGizmo(PlayerInterface player)
{
    #region Constants & State

    /// <summary>
    /// Default world-unit snap increment for the building grid (10 Kenshi units = 1 m).
    /// </summary>
    public const float DefaultGridUnits = 10f;

    /// <summary>
    /// Speed multiplier of the keys, and of the pointer during a drag, while precision mode is active (slows smoothly without snapping).
    /// </summary>
    public const float PrecisionScale = 0.20f;

    /// <summary>
    /// Outline colour for a selected already-placed furniture piece (bright brass-light).
    /// </summary>
    static readonly Vector4 SelectedFurnitureOutline = new(0.92f, 0.78f, 0.48f, 1.0f);

    /// <summary>
    /// Outline colour for a hovered movable furniture piece (soft brass).
    /// </summary>
    static readonly Vector4 HoveredFurnitureOutline = new(0.76f, 0.64f, 0.40f, 0.75f);

    /// <summary>
    /// Whether gizmo/edit mode was explicitly toggled on via the Actions plate (clears any held building so queued ghosts and placed items can
    /// be clicked and edited directly).
    /// </summary>
    public bool GizmoMode { get; private set; }

    /// <summary>
    /// Whether the gizmo shows all three rotation rings (Pitch/Yaw/Roll) instead of the translation arrows; only active in Level Editor Buildings mode.
    /// </summary>
    public bool RotateMode { get; set; }

    /// <summary>
    /// Whether the gizmo's translation arrows and rotation rings align to the selected object's own orientation (Local) instead of world/grid axes
    /// (Global).
    /// </summary>
    public bool LocalAxis { get; set; }

    /// <summary>
    /// Whether <paramref name="axis"/> is one of the rotation ring handles (<see cref="GizmoAxis.Yaw"/>, <see cref="GizmoAxis.Pitch"/>, or
    /// <see cref="GizmoAxis.Roll"/>).
    /// </summary>
    public static bool IsRotationAxis(GizmoAxis axis) => axis is GizmoAxis.Yaw or GizmoAxis.Pitch or GizmoAxis.Roll;

    /// <summary>
    /// Starting orientation frame for the active drag (frozen on press so the axes stay steady while dragging).
    /// </summary>
    Quaternion _dragFrame = Quaternion.Identity;

    /// <summary>
    /// Whether the user toggled precision mode on via the bottom-right button (Shift also activates precision while held; slows movement only).
    /// </summary>
    public bool PrecisionToggled { get; set; }

    /// <summary>
    /// Grid Snap choice on the Actions plate.
    /// </summary>
    public GridMode Grid { get; set; }

    /// <summary>
    /// Starting frame, independent of the floor currently under the moving preview.
    /// </summary>
    BuildGrid _dragGrid = BuildGrid.World;

    /// <summary>
    /// Index of the selected queued ghost in <see cref="BuildMode.BuildQueue"/>, or -1 when none is selected.
    /// </summary>
    public int SelectedQueuedIndex { get; private set; } = -1;

    /// <summary>
    /// Instance id of the selected already-placed player building or furniture piece, or null when none is selected.
    /// </summary>
    public string? SelectedSiteId { get; private set; }

    /// <summary>
    /// Placement key of the selected session-placed level-editor building, or null when none is selected.
    /// </summary>
    public string? SelectedLevelKey { get; private set; }

    /// <summary>
    /// Instance id of the movable player building or furniture piece currently under the mouse cursor, or null.
    /// </summary>
    public string? HoveredSiteId { get; private set; }

    /// <summary>
    /// Placement key of the movable session-placed level-editor building currently under the mouse cursor, or null.
    /// </summary>
    public string? HoveredLevelKey { get; private set; }

    /// <summary>
    /// Updates <see cref="SelectedLevelKey"/> when an undo/redo moves a session-placed level building across a zone boundary.
    /// </summary>
    internal void UpdateSelectedLevelKey(string key) => SelectedLevelKey = key;

    /// <summary>
    /// Axis currently being dragged (<see cref="GizmoAxis.None"/> when not dragging).
    /// </summary>
    public GizmoAxis ActiveAxis { get; private set; }

    /// <summary>
    /// Axis currently hovered in screen space (updated by <c>MeitouBuildWindow</c>).
    /// </summary>
    public GizmoAxis HoveredAxis { get; set; }

    /// <summary>
    /// World position at the start of the active drag.
    /// </summary>
    Vector3 _dragOriginPos;

    /// <summary>
    /// World rotation at the start of the active drag.
    /// </summary>
    Quaternion _dragOriginRot = Quaternion.Identity;

    /// <summary>
    /// Original queued ghost snapshot captured at drag start so Undo can restore its full pre-drag state.
    /// </summary>
    QueuedGhost? _dragOriginGhost;

    /// <summary>
    /// Axis parameter where the drag began (so delta starts at 0 with no jump on click).
    /// </summary>
    float _dragStartParam;

    /// <summary>
    /// Live preview world position while dragging.
    /// </summary>
    public Vector3 DragPosition { get; private set; }

    /// <summary>
    /// Live preview world rotation while dragging.
    /// </summary>
    public Quaternion DragRotation { get; private set; } = Quaternion.Identity;

    /// <summary>
    /// Latest placement judgment during a gizmo drag.
    /// </summary>
    public PlacementFailure DragFailure { get; private set; }

    /// <summary>
    /// Optional mod refusal message from the latest placement judgment during a drag.
    /// </summary>
    public string? DragRefusal { get; private set; }

    /// <summary>
    /// Floor and parent resolved at the latest dragged position.
    /// </summary>
    GhostFloor? _dragFloor;

    /// <summary>
    /// Hull resolved at the latest dragged position.
    /// </summary>
    Vector2[]? _dragHull;

    /// <summary>
    /// Initial world position recorded the first time each already-placed site is moved in this build session, enforcing the half-building move
    /// distance limit across consecutive drags.
    /// </summary>
    readonly Dictionary<string, Vector3> _siteMoveOrigins = new(StringComparer.Ordinal);

    /// <summary>
    /// Already-placed site ids whose Y axis was adjusted with the gizmo in this build session; sites not in this set keep their initial height
    /// relative to the surface underneath during horizontal drags.
    /// </summary>
    readonly HashSet<string> _siteYAdjusted = new(StringComparer.Ordinal);

    /// <summary>
    /// Initial height above the surface underneath recorded on each already-placed site's first gizmo drag in this build session.
    /// </summary>
    readonly Dictionary<string, float> _siteSurfaceOffsets = new(StringComparer.Ordinal);

    /// <summary>
    /// Session-placed level building keys whose Y axis was adjusted with the gizmo in this build session.
    /// </summary>
    readonly HashSet<string> _levelYAdjusted = new(StringComparer.Ordinal);

    /// <summary>
    /// Initial height above the surface underneath recorded on each session-placed level building's first gizmo drag in this build session.
    /// </summary>
    readonly Dictionary<string, float> _levelSurfaceOffsets = new(StringComparer.Ordinal);

    /// <summary>
    /// Base height above the surface underneath kept during horizontal drags while the selected object has not had its Y adjusted this session.
    /// </summary>
    float _dragBaseSurfaceOffset;

    /// <summary>
    /// Screen-space hit rectangle of the hovered target's floating delete button from the last frame, kept so moving the cursor onto the button does
    /// not drop <see cref="HoveredSiteId"/> / <see cref="HoveredLevelKey"/> and make the button flicker.
    /// </summary>
    internal UiRect? HoverDeleteRect { get; set; }

    /// <summary>
    /// True when the active keyboard nudge moved the target vertically.
    /// </summary>
    bool _nudgedY;

    /// <summary>
    /// Initial intersection point on the horizontal plane when starting a center-dot <see cref="GizmoAxis.XZ"/> drag.
    /// </summary>
    Vector3 _dragStartPlaneHit;

    /// <summary>
    /// Cursor bearing round the pivot at the last rotation-ring drag update (radians; null until the cursor is clear of the pivot).
    /// </summary>
    float? _dragLastCursorAngle;

    /// <summary>
    /// Last pointer screen position during a rotation-ring drag (fallback when viewing a vertical ring edge-on).
    /// </summary>
    Vector2 _dragLastMouse;

    /// <summary>
    /// The pointer as the current drag follows it: it moves with the mouse, at <see cref="PrecisionScale"/> in precision mode, so that the target
    /// follows it alike in both and switching precision in the middle of a drag moves nothing.
    /// </summary>
    Vector2 _dragPointer;

    /// <summary>
    /// The mouse position <see cref="_dragPointer"/> was last moved by.
    /// </summary>
    Vector2 _dragMouse;

    /// <summary>
    /// The host slows the pointer itself in precision mode (it locks the real one and draws it at the slowed place), so the mouse position arrives
    /// slowed already. A host that does not leaves the pointer ahead of the target.
    /// </summary>
    internal bool PointerSlowed { get; set; }

    /// <summary>
    /// Slope of the target under the current drag or nudge: the share of the ground's slope it tilts by, as a held ghost's tilt factor; null while
    /// its tilt does not come from the ground (<see cref="BuildMode.GizmoTilt"/>, the level editor) and it keeps the turn it has.
    /// </summary>
    float? _slope;

    /// <summary>
    /// The target's heading without its tilt as the current drag or nudge started, and a nudge's as it goes (radians).
    /// </summary>
    float _heading;

    /// <summary>
    /// The slope last set for the selected target, for level ground, where its tilt does not tell it; null since the selection changed.
    /// </summary>
    float? _selectedSlope;

    /// <summary>
    /// Slope change by Ctrl and the mouse since the last update.
    /// </summary>
    float _mouseTilt;

    /// <summary>
    /// Unsnapped turn accumulated during the current rotation-ring drag (radians).
    /// </summary>
    float _dragRawAngle;

    /// <summary>
    /// True while a nudge by the keys (+ - / &lt; &gt; / [ ]) or by Ctrl with the mouse is accumulating into <see cref="DragPosition"/> /
    /// <see cref="DragRotation"/> before committing on key release.
    /// </summary>
    bool _nudging;

    /// <summary>
    /// Whether the player has already confirmed a deletion via the "Are you sure?" box during the current build mode session.
    /// </summary>
    bool _deleteConfirmed;

    /// <summary>
    /// Turn applied so far by the current rotation-ring drag, after Grid Snap (radians, for the live readout).
    /// </summary>
    public float DragAngleRadians { get; private set; }

    /// <summary>
    /// Signed displacement vector in world units during the current drag (for live UI readout).
    /// </summary>
    public Vector3 DragDeltaVector { get; private set; }

    /// <summary>
    /// True while the current drag is clamped by <see cref="PlayerInterface.BuildMovesLimited"/>.
    /// </summary>
    public bool MoveLimitReached { get; private set; }

    /// <summary>
    /// Signed displacement along <see cref="ActiveAxis"/> in world units during the current drag (for live UI delta readout).
    /// </summary>
    public float DragDeltaUnits { get; private set; }

    /// <summary>
    /// Whether a gizmo target (queued ghost, placed building/furniture, or session-placed level building) is currently selected.
    /// </summary>
    public bool HasSelection => SelectedQueuedIndex >= 0 || SelectedSiteId is not null || SelectedLevelKey is not null;

    /// <summary>
    /// Whether an axis drag is currently in progress.
    /// </summary>
    public bool Dragging => ActiveAxis != GizmoAxis.None;

    /// <summary>
    /// Whether a live transform preview (mouse drag or keyboard nudge) is currently active.
    /// </summary>
    bool Previewing => Dragging || _nudging;

    /// <summary>
    /// Whether precision mode is active (either toggled on or Shift held). Precision slows movement smoothly without snapping.
    /// </summary>
    public bool IsPrecision(bool shiftHeld) => PrecisionToggled || shiftHeld;

    /// <summary>
    /// Whether world grid snapping and the building grid overlay are enabled.
    /// </summary>
    public bool IsGridSnap => Grid != GridMode.Off;

    /// <summary>
    /// Active grid cell size in world units (10 units = 1 m) matched to camera distance from <paramref name="anchor"/> and
    /// <paramref name="precision"/>, shared identically by placement snapping, gizmo axis snapping, and the drawn world grid overlay.
    /// </summary>
    public float GridStepFor(Vector3 anchor, bool precision)
    {
        float dist = Vector3.Distance(player.Eye, Dragging ? _dragOriginPos : anchor);
        float baseStep = dist < 75f ? 1f : dist < 220f ? 5f : DefaultGridUnits;
        return precision ? baseStep * 0.1f : baseStep;
    }

    /// <summary>
    /// Human-readable metric label for a world-unit grid step (10 Kenshi units = 1 m).
    /// </summary>
    public static string FormatGridStep(float units) => units switch
    {
        >= 9.5f => "1 m",
        >= 4.5f => "0.5 m",
        >= 0.95f => "10 cm",
        >= 0.45f => "5 cm",
        _ => "1 cm",
    };

    /// <summary>
    /// Reference for a cursor ghost on the picked floor.
    /// </summary>
    public BuildGrid GridFor(GhostFloor? on) => Grid == GridMode.Local && on is not null ? on.Grid : BuildGrid.World;

    /// <summary>
    /// Resolve the saved parent for both queued and placed targets before the drag begins.
    /// </summary>
    public BuildGrid TargetGrid(BuildMode build, string? parent, Vector3 position, int floor)
    {
        if (Dragging) return _dragGrid;
        if (Grid != GridMode.Local || parent is null || parent == SelectedSiteId) return BuildGrid.World;

        return GridFor(build.Services?.Placement.ParentFloor(parent, position, floor));
    }

    /// <summary>
    /// Active orientation frame of the gizmo for a target rotated by <paramref name="rotation"/>: the frozen drag frame while dragging, the
    /// object's own orientation when <see cref="LocalAxis"/> is enabled, else identity (world).
    /// </summary>
    public Quaternion ActiveFrame(Quaternion rotation)
    {
        if (Dragging) return _dragFrame;
        if (!LocalAxis) return Quaternion.Identity;

        return rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
    }

    /// <summary>
    /// Unit X, Y and Z translation axes for a gizmo using <paramref name="grid"/> and <paramref name="frame"/>: the object's own rotated axes when
    /// <see cref="LocalAxis"/> is enabled, else <paramref name="grid"/>'s horizontal axes with world +Y.
    /// </summary>
    public (Vector3 X, Vector3 Y, Vector3 Z) TranslationAxes(BuildGrid grid, Quaternion frame) => LocalAxis
        ? (Vector3.Transform(Vector3.UnitX, frame), Vector3.Transform(Vector3.UnitY, frame), Vector3.Transform(Vector3.UnitZ, frame))
        : (grid.X, Vector3.UnitY, grid.Z);

    /// <summary>
    /// Snaps an angle in radians to multiples of <paramref name="stepDegrees"/> degrees.
    /// </summary>
    public static float SnapAngle(float radians, float stepDegrees)
    {
        float stepRad = stepDegrees * (MathF.PI / 180f);
        return MathF.Round(radians / stepRad) * stepRad;
    }

    /// <summary>
    /// World point the gizmo handles sit on for a target at <paramref name="position"/>: lifted into the visual centre of the item (clamped so tall
    /// towers keep handles reachable).
    /// </summary>
    public static Vector3 HandleOrigin(Vector3 position, Vector3 boundsSize) =>
        position + new Vector3(0f, Math.Clamp(boundsSize.Y * 0.35f, 3f, 60f), 0f);

    #endregion

    #region Selection & Lifecycle

    /// <summary>
    /// Clears all selection, hover, and drag state (called when build mode opens or closes).
    /// </summary>
    public void Reset()
    {
        GizmoMode = false;
        RotateMode = false;
        SelectedQueuedIndex = -1;
        SelectedSiteId = null;
        SelectedLevelKey = null;
        HoveredSiteId = null;
        HoveredLevelKey = null;
        HoverDeleteRect = null;
        _deleteConfirmed = false;
        ActiveAxis = GizmoAxis.None;
        _nudging = false;
        _nudgedY = false;
        HoveredAxis = GizmoAxis.None;
        DragDeltaUnits = 0f;
        DragDeltaVector = Vector3.Zero;
        MoveLimitReached = false;
        _siteMoveOrigins.Clear();
        _siteYAdjusted.Clear();
        _siteSurfaceOffsets.Clear();
        _levelYAdjusted.Clear();
        _levelSurfaceOffsets.Clear();
        DragFailure = PlacementFailure.None;
        DragRefusal = null;
        _dragFloor = null;
        _dragHull = null;
    }

    /// <summary>
    /// Toggles Gizmo/Move mode from the Actions plate (or switches between Move and Rotate in Level Editor Buildings mode): turning it on clears
    /// any actively held new building and automatically attaches the gizmo to the most recently queued ghost if none is selected.
    /// </summary>
    public void SetGizmoMode(BuildMode build, bool on, bool rotate = false)
    {
        if (on)
        {
            if (Dragging) EndDrag(build, cancel: true);
            else if (_nudging) CommitNudge(build);
            GizmoMode = true;
            RotateMode = rotate && player.LevelEditorPanel.LevelBuild;
            build.BuildDiscarded = true;
            build.Ghost = null;
            if (!HasSelection && build.BuildQueue.Count > 0)
                SelectedQueuedIndex = build.BuildQueue.Count - 1;
        }
        else
        {
            ClearSelection();
        }
    }

    /// <summary>
    /// Drops any active gizmo selection and cancels an in-progress drag (called when picking a new building from the menu).
    /// </summary>
    public void ClearSelection()
    {
        if (Dragging) EndDrag(player.Build, cancel: true);
        else if (_nudging) CommitNudge(player.Build);
        GizmoMode = false;
        RotateMode = false;
        SelectedQueuedIndex = -1;
        SelectedSiteId = null;
        SelectedLevelKey = null;
        HoverDeleteRect = null;
        ActiveAxis = GizmoAxis.None;
        DragDeltaUnits = 0f;
        _selectedSlope = null;
        _mouseTilt = 0f;
    }

    /// <summary>
    /// Attempts to select a queued ghost, an already-placed movable player building/furniture piece, or (in Level Editor mode) a session-placed
    /// level building under <paramref name="pixel"/>.
    /// </summary>
    public bool TrySelectAt(BuildMode build, Vector2 pixel)
    {
        if (!build.Active || !player.NativeMeitouHud || player.Ray(pixel) is not { } ray) return false;
        if (_nudging) CommitNudge(build);

        int queuedIdx = build.FindQueuedUnderRay(ray);
        if (queuedIdx >= 0) return Select(queuedIdx, null, null);

        var (site, added) = PickNearestTarget(build, pixel, ray);
        if (site is not null) return Select(-1, site.Id, null);
        if (added is not null) return Select(-1, null, added.Key);
        return false;
    }

    /// <summary>
    /// Selects one target (a queued ghost's index, a placed site's id or a session level building's key; the others none) with a click sound.
    /// </summary>
    bool Select(int queued, string? siteId, string? levelKey)
    {
        GizmoMode = true;
        SelectedQueuedIndex = queued;
        SelectedSiteId = siteId;
        SelectedLevelKey = levelKey;
        ActiveAxis = GizmoAxis.None;
        _selectedSlope = null;
        _mouseTilt = 0f;
        player.InterfaceSounds.Sound("General_Click");
        return true;
    }

    /// <summary>
    /// Updates gizmo selection validity, hovered movable targets, active drag position, and keyboard adjustments of the selected target.
    /// </summary>
    public void Update(BuildMode build, float dt, bool shiftHeld, bool pointerOverUi, float rotateInput, float heightInput = 0f,
        float tiltInput = 0f)
    {
        if (!build.Active || !player.NativeMeitouHud)
        {
            HoveredSiteId = null;
            HoveredLevelKey = null;
            return;
        }

        DropStaleSelection(build);
        UpdateHover(build, pointerOverUi);
        if (Dragging)
        {
            bool precision = IsPrecision(shiftHeld);
            _dragPointer += (player.Mouse - _dragMouse) * (precision && !PointerSlowed ? PrecisionScale : 1f);
            _dragMouse = player.Mouse;
            UpdateAxisDrag(build, _dragPointer, precision, IsGridSnap);
            return;
        }

        // A nudge accumulates smoothly across frames (even while paused) and commits once on release, so Undo/Redo and the navmesh update run once.
        // So does the mouse's slope change, until Ctrl is up.
        bool nudged = HasSelection && dt > 0f && Nudge(build, dt, shiftHeld, rotateInput, heightInput, tiltInput);
        if (_nudging && !nudged && !build.MouseAdjusts(player.CtrlHeld, player.AltHeld)) CommitNudge(build);
    }

    /// <summary>
    /// Whether the slope of the selected piece can be changed: it tilts with the ground, by a factor of its own (<see cref="BuildMode.GizmoTilt"/>),
    /// outside the level editor, whose tilt is free.
    /// </summary>
    internal bool CanTilt(BuildMode build) => HasSelection && !player.LevelEditorPanel.LevelBuild && TargetInfo(build) is { } info
        && !info.Data.GhostMatchesSlope && SlopeOf(build, info.Data, info.Parent, info.Position, info.Rotation) is not null;

    /// <summary>
    /// Ctrl with the mouse changes the selected piece's slope by <paramref name="change"/>, applied at the next update.
    /// </summary>
    internal void TiltWithMouse(float change) => _mouseTilt += change;

    /// <summary>
    /// Drops a selection whose target is gone (its queued ghost, placed site or session level building), and the level editor's state outside it.
    /// </summary>
    void DropStaleSelection(BuildMode build)
    {
        if (!player.LevelEditorPanel.LevelBuild)
        {
            RotateMode = false;
            SelectedLevelKey = null;
            HoveredLevelKey = null;
        }

        if (SelectedQueuedIndex >= build.BuildQueue.Count)
        {
            SelectedQueuedIndex = -1;
            StopEditing();
        }

        if (SelectedSiteId is not null && FindSite(SelectedSiteId) is null)
        {
            SelectedSiteId = null;
            StopEditing();
        }

        if (SelectedLevelKey is not null && FindLevelPlacement(SelectedLevelKey) is null)
        {
            SelectedLevelKey = null;
            StopEditing();
        }
    }

    /// <summary>
    /// Ends a drag or nudge without committing it (its target is gone).
    /// </summary>
    void StopEditing()
    {
        ActiveAxis = GizmoAxis.None;
        _nudging = false;
    }

    /// <summary>
    /// The movable building, furniture piece or session level building under the cursor while it is over the world and nothing is dragged.
    /// Keeps the current hovered target while the pointer sits over its floating delete button so the button does not flicker.
    /// </summary>
    void UpdateHover(BuildMode build, bool pointerOverUi)
    {
        if (!Dragging && build.WallLine is null && HoverDeleteRect is { } deleteRect
            && deleteRect.Contains(player.Mouse.X, player.Mouse.Y)
            && (HoveredSiteId is { } keepSite && FindSite(keepSite) is not null
                || HoveredLevelKey is { } keepLevel && FindLevelPlacement(keepLevel) is not null))
        {
            return;
        }

        HoveredSiteId = null;
        HoveredLevelKey = null;
        if (pointerOverUi || Dragging || build.WallLine is not null || player.Ray(player.Mouse) is not { } hoverRay) return;

        var (hoveredSite, hoveredLevel) = PickNearestTarget(build, player.Mouse, hoverRay);
        if (hoveredSite is not null) HoveredSiteId = hoveredSite.Id;
        else if (hoveredLevel is not null) HoveredLevelKey = hoveredLevel.Key;
    }

    /// <summary>
    /// The adjustments of the selected target by the keys when no live building is held, and by Ctrl with the mouse: &lt; &gt; yaw, [ ] and the
    /// mouse the slope, and in the level editor + - height and [ ] tilt. Returns whether one moved it this frame.
    /// </summary>
    bool Nudge(BuildMode build, float dt, bool shiftHeld, float rotateInput, float heightInput, float tiltInput)
    {
        bool level = player.LevelEditorPanel.LevelBuild;
        float scale = IsPrecision(shiftHeld) ? PrecisionScale : 1f;
        float dy = level && MathF.Abs(heightInput) > 0.01f
            ? heightInput * BuildMode.MoveUnitsPerSecond * scale * dt
            : 0f;
        float yaw = MathF.Abs(rotateInput) > 0.01f
            ? rotateInput * BuildMode.RotateDegreesPerSecond * scale * (MathF.PI / 180f) * dt
            : 0f;
        float pitch = level && MathF.Abs(tiltInput) > 0.01f
            ? tiltInput * BuildMode.RotateDegreesPerSecond * 0.5f * scale * (MathF.PI / 180f) * dt
            : 0f;
        float slope = _mouseTilt + (!level && MathF.Abs(tiltInput) > 0.01f ? tiltInput * BuildMode.TiltPerSecond * scale * dt : 0f);
        _mouseTilt = 0f;
        if (dy == 0f && yaw == 0f && pitch == 0f && slope == 0f) return false;

        NudgeSelected(build, dy, yaw, pitch, slope);
        return true;
    }

    #endregion

    #region Axis Dragging

    /// <summary>
    /// Starts dragging the selected queued ghost or placed furniture along <paramref name="axis"/>.
    /// </summary>
    public bool BeginAxisDrag(BuildMode build, GizmoAxis axis, Vector2 mouse)
    {
        if (_nudging) CommitNudge(build);
        if (axis == GizmoAxis.None || !HasSelection || player.Ray(mouse) is not { } ray) return false;
        if (TargetInfo(build) is not { } info) return false;

        var startFrame = LocalAxis && info.Rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(info.Rotation) : Quaternion.Identity;
        var planeNormal = LocalAxis ? Vector3.Transform(Vector3.UnitY, startFrame) : Vector3.UnitY;
        if (axis == GizmoAxis.XZ && !TryHitPlane(ray, info.Position, planeNormal, out _dragStartPlaneHit))
            return false;

        if (SelectedSiteId is { } siteId) _siteMoveOrigins.TryAdd(siteId, info.Position);

        _dragGrid = TargetGrid(build, info.Parent, info.Position, info.Floor);
        _dragFrame = startFrame;
        ActiveAxis = axis;
        _dragOriginPos = info.Position;
        _dragBaseSurfaceOffset = ResolveBaseSurfaceOffset(build, info.Data, info.Parent, info.Position);
        _dragOriginRot = info.Rotation;
        _dragOriginGhost = SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count
            ? build.BuildQueue[SelectedQueuedIndex]
            : null;
        DragPosition = info.Position;
        DragRotation = info.Rotation;
        DragDeltaUnits = 0f;
        DragDeltaVector = Vector3.Zero;
        DragAngleRadians = 0f;
        _dragRawAngle = 0f;
        _dragLastCursorAngle = null;
        _dragLastMouse = _dragPointer = _dragMouse = mouse;
        ReadSlope(build, info.Data, info.Parent, info.Position, info.Rotation);
        MoveLimitReached = false;
        DragFailure = PlacementFailure.None;
        DragRefusal = null;
        _dragFloor = null;
        _dragHull = null;

        if (axis != GizmoAxis.XZ && !IsRotationAxis(axis))
        {
            var axisDir = AxisVector(axis);
            _dragStartParam = ClosestParamOnAxis(_dragOriginPos, axisDir, ray.Origin, ray.Direction);
        }

        return true;
    }

    /// <summary>
    /// Takes the heading and the slope of a target turned by <paramref name="rotation"/> at <paramref name="position"/> apart, as a drag or nudge
    /// starts: how much of the slope under it it has. On level ground that does not show: the one it was last given while selected, else the one a
    /// new building takes.
    /// </summary>
    void ReadSlope(BuildMode build, BuildingBuildData data, string? parent, Vector3 position, Quaternion rotation)
    {
        _heading = HeadingAndTilt(rotation).Heading;
        _slope = player.LevelEditorPanel.LevelBuild ? null : SlopeOf(build, data, parent, position, rotation);
    }

    /// <summary>
    /// The share of the slope under it that a target has; null for one that keeps the turn it has: its turn does not come from the ground, or it
    /// leans another way than the ground there does (<see cref="FreeLean"/>), as the level editor turns things.
    /// </summary>
    float? SlopeOf(BuildMode build, BuildingBuildData data, string? parent, Vector3 position, Quaternion rotation)
    {
        var (heading, tilt) = HeadingAndTilt(rotation);
        if (build.GizmoSlope(data, position, heading, parent, SelectedSiteId) is not { } ground) return null;

        float share = ground < LevelGround ? _selectedSlope ?? build.TiltFactor : Math.Clamp(tilt / ground, 0f, 1f);
        if (build.GizmoTilt(data, position, heading, share, parent, SelectedSiteId) is not { } seated) return null;

        float cos = Vector3.Dot(Vector3.Transform(Vector3.UnitY, seated), Vector3.Transform(Vector3.UnitY, Quaternion.Normalize(rotation)));
        return tilt > FreeLean && cos < MathF.Cos(FreeLean) ? null : share;
    }

    /// <summary>
    /// The slope (radians) below which a target's tilt does not tell its factor.
    /// </summary>
    const float LevelGround = 0.5f * MathF.PI / 180f;

    /// <summary>
    /// The lean (radians) away from the one the ground gives above which a target keeps its own (engine choice: a building of an original save can
    /// be a little off).
    /// </summary>
    const float FreeLean = 3f * MathF.PI / 180f;

    /// <summary>
    /// A rotation as <see cref="BuildMode"/>'s ghosts have it, a turn about the vertical and then a tilt about a level axis, taken apart into the
    /// two angles (radians).
    /// </summary>
    internal static (float Heading, float Tilt) HeadingAndTilt(Quaternion rotation)
    {
        var turn = Quaternion.Normalize(rotation);
        var up = Vector3.Transform(Vector3.UnitY, turn);
        var axis = Vector3.Cross(Vector3.UnitY, up);
        float tilt = MathF.Atan2(axis.Length(), up.Y);
        if (axis.LengthSquared() > 1e-10f)
            turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), -tilt) * turn;
        return (2f * MathF.Atan2(turn.Y, turn.W), tilt);
    }

    /// <summary>
    /// The target's turn at <paramref name="position"/> with <paramref name="heading"/>, tilted to what is under it by its slope; null where it
    /// keeps the turn it has.
    /// </summary>
    Quaternion? OnSlope(BuildMode build, BuildingBuildData data, string? parent, Vector3 position, float heading) =>
        _slope is { } slope ? build.GizmoTilt(data, position, heading, slope, parent, SelectedSiteId) : null;

    /// <summary>
    /// Finishes or cancels the current axis drag, committing the new position to the queued ghost or sending <see cref="MoveBuilding"/>.
    /// </summary>
    public void EndDrag(BuildMode build, bool cancel)
    {
        if (!Dragging) return;

        var axis = ActiveAxis;
        ActiveAxis = GizmoAxis.None;
        if (axis == GizmoAxis.None) return;

        if (cancel)
        {
            RestoreOriginal(build);
            DragFailure = PlacementFailure.None;
            DragRefusal = null;
            return;
        }

        bool valid = DragFailure == PlacementFailure.None || player.LevelEditorPanel.LevelBuild;
        if (!valid)
        {
            player.InterfaceSounds.Sound("Building_Cant_Build_There");
            player.Notice(PlacementCheck.Message(DragFailure, DragRefusal), error: true);
            RestoreOriginal(build);
            DragFailure = PlacementFailure.None;
            DragRefusal = null;
            return;
        }

        bool movedVertically = MathF.Abs(DragPosition.Y - _dragOriginPos.Y) > 1e-3f
            && (axis == GizmoAxis.Y || (LocalAxis && MathF.Abs(AxisVector(GizmoAxis.Y).Y) < 0.999f));
        CommitTransform(build, playSound: true, yAdjusted: movedVertically);
    }

    /// <summary>
    /// Commits the accumulated <see cref="DragPosition"/> / <see cref="DragRotation"/> to the selected queued ghost, placed player building, or
    /// session-placed level building and records one Undo/Redo history entry.
    /// </summary>
    void CommitTransform(BuildMode build, bool playSound, bool yAdjusted = false)
    {
        string? place = null;
        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count) place = CommitQueued(build, yAdjusted);
        else if (SelectedSiteId is { } siteId && FindSite(siteId) is { } site) place = CommitSite(build, site, yAdjusted);
        else if (SelectedLevelKey is { } levelKey && FindLevelPlacement(levelKey) is { } level
                && player.LevelEditorPanel.Services?.Move is { } moveLevel)
            place = CommitLevel(build, level, moveLevel, yAdjusted);

        if (playSound && place is not null) player.InterfaceSounds.Sound("Building_Place", "Building_Place", place);
        _dragOriginGhost = null;
        MoveLimitReached = false;
        DragFailure = PlacementFailure.None;
        DragRefusal = null;
    }

    /// <summary>
    /// The selected queued ghost takes the dragged transform; returns the place sound's switch.
    /// </summary>
    string CommitQueued(BuildMode build, bool yAdjusted)
    {
        build.ReplaceQueuedTransform(SelectedQueuedIndex, DragPosition, DragRotation, _dragFloor, _dragHull,
            yAdjusted: yAdjusted ? true : null, surfaceOffset: _dragBaseSurfaceOffset);
        if (_dragOriginGhost is { } before && (DragPosition != _dragOriginPos || DragRotation != _dragOriginRot))
            build.RecordQueueMove(SelectedQueuedIndex, before, build.BuildQueue[SelectedQueuedIndex]);

        return _dragFloor is null || !_dragFloor.Covered ? "Outdoors" : "Indoors";
    }

    /// <summary>
    /// The selected placed player building or furniture piece is moved to the dragged transform (only furniture takes the floor under it); returns
    /// the place sound's switch.
    /// </summary>
    string CommitSite(BuildMode build, BuildingSnapshot site, bool yAdjusted)
    {
        if (yAdjusted) _siteYAdjusted.Add(site.Id);
        bool furniture = build.DataOf(site.Record) is { } data && IsFurnitureRecord(data, site.Parent);
        int floor = furniture ? _dragFloor?.Floor ?? site.Floor : site.Floor;
        string? parent = furniture ? _dragFloor?.Parent ?? site.Parent : site.Parent;
        bool outside = furniture && _dragFloor is not null ? _dragFloor.Outside : site.Outside;
        if (DragPosition != site.Position || DragRotation != site.Rotation || floor != site.Floor || parent != site.Parent || outside != site.Outside)
        {
            build.RecordSiteMove(site.Id, site.Position, site.Rotation, site.Floor, site.Parent, site.Outside,
                DragPosition, DragRotation, floor, parent, outside);
        }

        player.Say(MakeMoveCommand(site.Id, DragPosition, DragRotation, floor, parent, outside));
        return parent is null || outside ? "Outdoors" : "Indoors";
    }

    /// <summary>
    /// Builds the relocate command for a site: <see cref="DebugMoveBuilding"/> when the level editor is open for an admin (allowing town-owned,
    /// other-faction and ruined sites and bypassing road-block checks), else <see cref="MoveBuilding"/>.
    /// </summary>
    internal Simulation.SimCommand MakeMoveCommand(string siteId, Vector3 position, Quaternion rotation, int floor, string? parent, bool outside) =>
        player.LevelEditorPanel.LevelEditor && player.Session.MayCheat
            ? new DebugMoveBuilding(siteId, position, rotation, floor, parent, outside) { Tick = player.Session.CommandTick }
            : new MoveBuilding(siteId, position, rotation, floor, parent, outside) { Tick = player.Session.CommandTick };

    /// <summary>
    /// The selected session level building is moved to the dragged transform through the level editor's moves (its key changes when it crosses into
    /// another zone); returns the place sound's switch.
    /// </summary>
    string CommitLevel(BuildMode build, BuildingPlacement level, Func<string, Vector3, Quaternion, string?> moveLevel, bool yAdjusted)
    {
        var oldPos = WorldPositionOf(level);
        string activeKey = level.Key;
        bool moved = DragPosition != oldPos || DragRotation != level.Rotation;
        if (moved && moveLevel(level.Key, DragPosition, DragRotation) is { } nextKey)
        {
            if (nextKey != level.Key)
            {
                if (_levelYAdjusted.Remove(level.Key)) _levelYAdjusted.Add(nextKey);
                if (_levelSurfaceOffsets.Remove(level.Key, out float offset)) _levelSurfaceOffsets[nextKey] = offset;
            }

            SelectedLevelKey = nextKey;
            activeKey = nextKey;
            build.RecordLevelMove(level.Key, nextKey, oldPos, level.Rotation, DragPosition, DragRotation);
        }

        if (yAdjusted) _levelYAdjusted.Add(activeKey);
        return "Outdoors";
    }

    /// <summary>
    /// Updates <see cref="DragPosition"/> from the cursor ray projected onto <see cref="ActiveAxis"/> (or horizontal plane for
    /// <see cref="GizmoAxis.XZ"/>): Grid Snap locks onto the visible grid increment, and the optional half-building move limit clamps displacement
    /// from the building's original position. A piece moved across the ground tilts to it as a new one does (<see cref="OnSlope"/>).
    /// </summary>
    void UpdateAxisDrag(BuildMode build, Vector2 mouse, bool precision, bool gridSnap)
    {
        if (player.Ray(mouse) is not { } ray || TargetInfo(build) is not { } info) return;

        if (IsRotationAxis(ActiveAxis))
        {
            UpdateRotationDrag(ActiveAxis, ray, mouse, info.BoundsSize, precision, gridSnap);
            if (ActiveAxis == GizmoAxis.Yaw && DragAngleRadians != 0f
                && OnSlope(build, info.Data, info.Parent, DragPosition, _heading + DragAngleRadians) is { } turned)
            {
                DragRotation = turned;
            }

            JudgeDrag(build, info.Data, info.Parent, info.Floor);
            return;
        }

        Vector3 next;
        var (axisX, axisY, axisZ) = TranslationAxes(_dragGrid, _dragFrame);
        bool horizontalLocal = !LocalAxis || MathF.Abs(axisY.Y) >= 0.999f;
        if (ActiveAxis == GizmoAxis.XZ)
        {
            if (!TryHitPlane(ray, _dragOriginPos, axisY, out var planeHit)) return;

            var deltaVec = planeHit - _dragStartPlaneHit;
            if (horizontalLocal) deltaVec = deltaVec with { Y = 0f };
            if (gridSnap && LocalAxis)
            {
                float step = GridStepFor(_dragOriginPos, precision);
                float sx = BuildGrid.SnapAxis(Vector3.Dot(deltaVec, axisX), step);
                float sz = BuildGrid.SnapAxis(Vector3.Dot(deltaVec, axisZ), step);
                deltaVec = axisX * sx + axisZ * sz;
            }

            next = _dragOriginPos + deltaVec;
        }
        else
        {
            var axisDir = AxisVector(ActiveAxis);
            float param = ClosestParamOnAxis(_dragOriginPos, axisDir, ray.Origin, ray.Direction);
            float delta = param - _dragStartParam;
            if (gridSnap && LocalAxis) delta = BuildGrid.SnapAxis(delta, GridStepFor(_dragOriginPos, precision));

            next = _dragOriginPos + axisDir * delta;
        }

        if (gridSnap && !LocalAxis) next = _dragGrid.Snap(next, GridStepFor(_dragOriginPos, precision), ActiveAxis);

        // Clamp horizontal displacement before sampling SurfaceY so dragging uphill past maxXZ never adopts distant higher terrain at the clamped XZ.
        if (player.BuildMovesLimited && !player.LevelEditorPanel.LevelBuild && !IsFurnitureRecord(info.Data, info.Parent)
            && ActiveAxis is GizmoAxis.X or GizmoAxis.Z or GizmoAxis.XZ && MoveLimitOrigin(build) is { } limitAnchor)
        {
            float maxXZ = MathF.Max(2f, MathF.Max(info.BoundsSize.X, info.BoundsSize.Z) * 0.5f);
            var horiz = new Vector2(next.X - limitAnchor.X, next.Z - limitAnchor.Z);
            float hLen = horiz.Length();
            if (hLen > maxXZ)
            {
                horiz *= maxXZ / hLen;
                next = new Vector3(limitAnchor.X + horiz.X, next.Y, limitAnchor.Z + horiz.Y);
            }
        }

        if (!IsYAdjusted(build) && horizontalLocal && ActiveAxis is GizmoAxis.X or GizmoAxis.Z or GizmoAxis.XZ)
            next = next with { Y = SurfaceY(build, info.Data, info.Parent, next) + _dragBaseSurfaceOffset };

        next = ClampToMoveLimit(build, next, info.Data, info.Parent, info.BoundsSize, out bool clamped);
        MoveLimitReached = clamped;
        var joined = JoinSocket(build, info.Data, info.Parent, info.Floor, info.BoundsSize, precision, ref next);
        if (joined is null && horizontalLocal && ActiveAxis != GizmoAxis.Y)
        {
            bool moved = next.X != _dragOriginPos.X || next.Z != _dragOriginPos.Z;
            DragRotation = moved ? OnSlope(build, info.Data, info.Parent, next, _heading) ?? _dragOriginRot : _dragOriginRot;
        }

        DragDeltaVector = next - _dragOriginPos;
        DragDeltaUnits = ActiveAxis == GizmoAxis.XZ
            ? MathF.Sqrt(MathF.Pow(Vector3.Dot(DragDeltaVector, axisX), 2f) + MathF.Pow(Vector3.Dot(DragDeltaVector, axisZ), 2f))
            : Vector3.Dot(DragDeltaVector, AxisVector(ActiveAxis));
        DragPosition = next;
        JudgeDrag(build, info.Data, info.Parent, info.Floor, joined);
    }

    /// <summary>
    /// A piece dragged across the ground joins a snap socket one of its own ends comes near (<see cref="SocketSnap"/>, engine extension), turning
    /// with it, unless Precision is on or the joint lies past the move limit; returns the evaluated snap, updating <paramref name="next"/>.
    /// </summary>
    SocketSnap.SnapResult? JoinSocket(BuildMode build, BuildingBuildData data, string? parent, int floor, Vector3 boundsSize, bool precision,
        ref Vector3 next)
    {
        if (ActiveAxis != GizmoAxis.XZ) return null;

        DragRotation = _dragOriginRot;
        if (precision) return null;
        if (build.GizmoSocket(data, next, _dragOriginRot, parent, floor, SelectedSiteId, SelectedQueuedIndex) is not { } joint) return null;

        var jointPos = joint.Query.Position;
        ClampToMoveLimit(build, jointPos, data, parent, boundsSize, out bool past);
        if (past) return null;

        MoveLimitReached = false;
        (next, DragRotation) = (jointPos, joint.Query.Rotation);
        return joint;
    }

    /// <summary>
    /// Turns <see cref="DragRotation"/> about the active rotation axis (<see cref="GizmoAxis.Yaw"/> +Y, <see cref="GizmoAxis.Pitch"/> +X, or
    /// <see cref="GizmoAxis.Roll"/> +Z) by how far the cursor has swept round the pivot on that ring's plane (with a smooth horizontal mouse
    /// fallback when viewing a vertical ring nearly edge-on): Grid Snap locks it to 15° (5° with Precision).
    /// </summary>
    void UpdateRotationDrag(GizmoAxis axis, (Vector3 Origin, Vector3 Direction) ray, Vector2 mouse, Vector3 boundsSize, bool precision,
        bool gridSnap)
    {
        var (axisDir, basisU, basisV) = RotationBasis(axis, _dragFrame);
        var pivot = HandleOrigin(_dragOriginPos, boundsSize);
        if (TryHitPlane(ray, pivot, axisDir, out var hit))
        {
            var rel = hit - pivot;
            float u = Vector3.Dot(rel, basisU);
            float v = Vector3.Dot(rel, basisV);
            if (u * u + v * v >= 1.5f * 1.5f)
            {
                float angle = MathF.Atan2(u, v);
                if (_dragLastCursorAngle is { } prev)
                {
                    _dragRawAngle += BuildMode.WrapAngle(angle - prev);
                }

                _dragLastCursorAngle = angle;
            }
        }
        else
        {
            float dx = mouse.X - _dragLastMouse.X;
            _dragRawAngle += dx * 0.008f;
            _dragLastCursorAngle = null;
        }

        _dragLastMouse = mouse;
        DragAngleRadians = gridSnap ? SnapAngle(_dragRawAngle, precision ? 5f : 15f) : _dragRawAngle;
        DragRotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axisDir, DragAngleRadians) * _dragOriginRot);
        DragPosition = _dragOriginPos;
    }

    /// <summary>
    /// Rotation axis vector and orthonormal plane basis <c>(u, v)</c> for <see cref="GizmoAxis.Yaw"/>, <see cref="GizmoAxis.Pitch"/>, and
    /// <see cref="GizmoAxis.Roll"/>, rotated by <paramref name="frame"/> (identity for world axes, the object's rotation for Local).
    /// </summary>
    internal static (Vector3 Axis, Vector3 BasisU, Vector3 BasisV) RotationBasis(GizmoAxis axis, Quaternion frame = default)
    {
        var (a, u, v) = axis switch
        {
            GizmoAxis.Pitch => (Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            GizmoAxis.Roll => (Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX),
            _ => (Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
        };
        if (frame == default || frame == Quaternion.Identity) return (a, u, v);

        return (Vector3.Transform(a, frame), Vector3.Transform(u, frame), Vector3.Transform(v, frame));
    }

    /// <summary>
    /// Intersects <paramref name="ray"/> with the plane through <paramref name="origin"/> with unit normal <paramref name="normal"/>.
    /// Rejects grazing angles (|dot| &lt;= 0.12) so vertical rings do not jump when viewed edge-on.
    /// </summary>
    static bool TryHitPlane((Vector3 Origin, Vector3 Direction) ray, Vector3 origin, Vector3 normal, out Vector3 hit)
    {
        hit = default;
        float denom = Vector3.Dot(ray.Direction, normal);
        if (MathF.Abs(denom) <= 0.12f) return false;

        float t = Vector3.Dot(origin - ray.Origin, normal) / denom;
        if (t <= 0f || t > 10000f) return false;

        hit = ray.Origin + ray.Direction * t;
        return true;
    }

    /// <summary>
    /// Judges the dragged transform (<see cref="DragPosition"/>, <see cref="DragRotation"/>; at a snap socket's joint as <paramref name="joined"/>
    /// has it) for placement and moves a queued ghost along with it.
    /// </summary>
    void JudgeDrag(BuildMode build, BuildingBuildData data, string? parent, int floor, SocketSnap.SnapResult? joined = null)
    {
        var check = build.JudgeGizmoPosition(data, DragPosition, DragRotation, parent, floor, SelectedSiteId, SelectedQueuedIndex, joined);
        DragFailure = check.Failure;
        DragRefusal = check.Refusal;
        _dragFloor = check.Floor;
        _dragHull = check.Hull;

        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count)
            build.ReplaceQueuedTransform(SelectedQueuedIndex, DragPosition, DragRotation, _dragFloor, _dragHull);
    }

    /// <summary>
    /// Intersects <paramref name="ray"/> with the horizontal plane <c>Y = planeY</c>.
    /// </summary>
    static bool TryHitHorizontalPlane((Vector3 Origin, Vector3 Direction) ray, float planeY, out Vector3 hit)
    {
        hit = default;
        if (MathF.Abs(ray.Direction.Y) < 1e-4f) return false;
        float t = (planeY - ray.Origin.Y) / ray.Direction.Y;
        if (t <= 0f || t > 10000f) return false;
        hit = ray.Origin + ray.Direction * t;
        return true;
    }

    /// <summary>
    /// Returns the original anchor position used for the half-building move limit (a queued ghost's initial placement position or an already-placed
    /// site's first pre-move position in this build session).
    /// </summary>
    Vector3? MoveLimitOrigin(BuildMode build)
    {
        if (SelectedSiteId is { } siteId && _siteMoveOrigins.TryGetValue(siteId, out var siteOrigin))
            return siteOrigin;

        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count)
        {
            var queued = build.BuildQueue[SelectedQueuedIndex];
            return queued.GizmoOriginPosition ?? _dragOriginPos;
        }

        return null;
    }

    /// <summary>
    /// Whether the currently selected gizmo target has already had its Y adjusted in the current build session.
    /// </summary>
    bool IsYAdjusted(BuildMode build)
    {
        if (SelectedSiteId is { } siteId) return _siteYAdjusted.Contains(siteId);
        if (SelectedLevelKey is { } levelKey) return _levelYAdjusted.Contains(levelKey);
        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count)
            return build.BuildQueue[SelectedQueuedIndex].GizmoYAdjusted;

        return false;
    }

    /// <summary>
    /// Resolves and caches the initial height above the surface underneath for the currently selected gizmo target on its first drag in this build
    /// session.
    /// </summary>
    float ResolveBaseSurfaceOffset(BuildMode build, BuildingBuildData data, string? parent, Vector3 position)
    {
        float currentOffset = position.Y - SurfaceY(build, data, parent, position);
        if (SelectedSiteId is { } siteId)
        {
            _siteSurfaceOffsets.TryAdd(siteId, currentOffset);
            return _siteSurfaceOffsets[siteId];
        }

        if (SelectedLevelKey is { } levelKey)
        {
            _levelSurfaceOffsets.TryAdd(levelKey, currentOffset);
            return _levelSurfaceOffsets[levelKey];
        }

        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count)
            return build.BuildQueue[SelectedQueuedIndex].GizmoSurfaceOffset ?? currentOffset;

        return currentOffset;
    }

    /// <summary>
    /// Height of the surface directly underneath <paramref name="candidate"/>: building floor / walkway / terrain for furniture, terrain for other
    /// buildings.
    /// </summary>
    float SurfaceY(BuildMode build, BuildingBuildData data, string? parent, Vector3 candidate) =>
        IsFurnitureRecord(data, parent)
            ? FurnitureSurfaceY(build, data, candidate)
            : player.Ground(candidate.X, candidate.Z);

    /// <summary>
    /// Clamps <paramref name="candidate"/> to the build move limit when active: furniture is clamped only on Y (half its height, at least 2 units)
    /// relative to the surface underneath it; other buildings are clamped horizontally and vertically to half their size from their move-limit anchor.
    /// </summary>
    Vector3 ClampToMoveLimit(BuildMode build, Vector3 candidate, BuildingBuildData data, string? parent, Vector3 boundsSize, out bool clamped)
    {
        clamped = false;
        if (!player.BuildMovesLimited || player.LevelEditorPanel.LevelBuild) return candidate;

        if (IsFurnitureRecord(data, parent))
            return ClampFurnitureY(candidate, FurnitureSurfaceY(build, data, candidate), boundsSize, out clamped);

        return MoveLimitOrigin(build) is { } anchor
            ? ClampToHalfBuildingSize(candidate, anchor, boundsSize, out clamped)
            : candidate;
    }

    /// <summary>
    /// Height of the surface directly underneath <paramref name="candidate"/> for furniture Y-limit clamping: the building floor under it (or its
    /// ceiling for ceiling-mounted pieces), else a raised walkable surface outside rooms (such as a wall walkway), else the terrain.
    /// </summary>
    float FurnitureSurfaceY(BuildMode build, BuildingBuildData data, Vector3 candidate)
    {
        float ground = player.Ground(candidate.X, candidate.Z);
        float baseY = ActiveAxis == GizmoAxis.Y ? MathF.Min(_dragOriginPos.Y, candidate.Y) : _dragOriginPos.Y;
        // A ceiling piece's probe starts at the piece: above it lies the floor of the next level (BuildMode.FloorProbe).
        float probeY = data.CeilingPlacement ? baseY : MathF.Max(baseY, ground) + (ActiveAxis == GizmoAxis.Y ? 2f : 4f);
        var probe = new Vector3(candidate.X, probeY, candidate.Z);
        float reach = MathF.Max(24f, probeY - ground + 4f);

        if (build.Services?.Placement.FloorAlong(probe, -Vector3.UnitY, reach) is { } floorHit
            && !string.Equals(floorHit.Floor.Parent, SelectedSiteId, StringComparison.Ordinal))
        {
            return data.CeilingPlacement && floorHit.Floor.Ceiling is { } ceiling ? ceiling : floorHit.Position.Y;
        }

        if (player.Picking.SurfaceMoveHit?.Invoke(probe, -Vector3.UnitY, reach) is { } walkway)
            return walkway.Y;

        return ground;
    }

    /// <summary>
    /// Clamps only <paramref name="candidate"/>'s Y coordinate to at most half the furniture piece's height (at least 2 units) above or below
    /// <paramref name="surfaceY"/>.
    /// </summary>
    static Vector3 ClampFurnitureY(Vector3 candidate, float surfaceY, Vector3 boundsSize, out bool clamped)
    {
        float maxY = MathF.Max(2f, boundsSize.Y * 0.5f);
        float dy = candidate.Y - surfaceY;
        float clampedY = Math.Clamp(dy, -maxY, maxY);
        clamped = MathF.Abs(clampedY - dy) > 1e-4f;
        return candidate with { Y = surfaceY + clampedY };
    }

    /// <summary>
    /// Clamps <paramref name="candidate"/> horizontally to half the building's footprint from <paramref name="anchor"/>, and vertically relative to
    /// the terrain at the clamped <c>(X, Z)</c> so downhill drags stay grounded and dragging downward along Y always reaches the ground.
    /// </summary>
    Vector3 ClampToHalfBuildingSize(Vector3 candidate, Vector3 anchor, Vector3 boundsSize, out bool clamped)
    {
        clamped = false;
        float maxXZ = MathF.Max(2f, MathF.Max(boundsSize.X, boundsSize.Z) * 0.5f);
        float maxY = MathF.Max(2f, boundsSize.Y * 0.5f);

        var horiz = new Vector2(candidate.X - anchor.X, candidate.Z - anchor.Z);
        float hLen = horiz.Length();
        if (hLen > maxXZ)
        {
            horiz *= maxXZ / hLen;
            clamped = true;
        }

        float clampedX = anchor.X + horiz.X, clampedZ = anchor.Z + horiz.Y;
        float surfaceY = player.Ground(clampedX, clampedZ);
        float anchorOffset = anchor.Y - player.Ground(anchor.X, anchor.Z);
        float minY = surfaceY - maxY;
        float maxYBound = surfaceY + MathF.Max(maxY, anchorOffset);
        float clampedY = Math.Clamp(candidate.Y, minY, maxYBound);
        if (MathF.Abs(clampedY - candidate.Y) > 1e-4f) clamped = true;

        return new Vector3(clampedX, clampedY, clampedZ);
    }

    /// <summary>
    /// Restores a queued ghost to its pre-drag transform when a drag is cancelled or invalid.
    /// </summary>
    void RestoreOriginal(BuildMode build)
    {
        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count)
            build.ReplaceQueuedTransform(SelectedQueuedIndex, _dragOriginPos, _dragOriginRot, floor: null, hull: null);
    }

    /// <summary>
    /// Accumulates adjustments (height <paramref name="dy"/>, yaw <paramref name="yaw"/> about +Y, pitch <paramref name="pitch"/> about +X, and
    /// <paramref name="slope"/>, how much of the ground's slope it takes) into the live transform preview; committed once on key release via
    /// <see cref="CommitNudge"/>.
    /// </summary>
    void NudgeSelected(BuildMode build, float dy, float yaw, float pitch, float slope)
    {
        if (TargetInfo(build) is not { } info) return;
        if (!_nudging)
        {
            BeginNudge(build, info.Position, info.Rotation);
            ReadSlope(build, info.Data, info.Parent, info.Position, info.Rotation);
        }

        if (slope != 0f && _slope is { } had) _selectedSlope = _slope = Math.Clamp(had + slope, 0f, 1f);
        _heading += yaw;
        if (OnSlope(build, info.Data, info.Parent, DragPosition, _heading) is { } seated)
        {
            DragRotation = seated;
            JudgeDrag(build, info.Data, info.Parent, info.Floor);
            return;
        }

        var frame = LocalAxis && DragRotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(DragRotation) : Quaternion.Identity;
        var turn = Quaternion.Identity;
        if (yaw != 0f) turn = Quaternion.CreateFromAxisAngle(Vector3.Transform(Vector3.UnitY, frame), yaw) * turn;
        if (pitch != 0f) turn = Quaternion.CreateFromAxisAngle(Vector3.Transform(Vector3.UnitX, frame), pitch) * turn;
        if (turn != Quaternion.Identity) turn = Quaternion.Normalize(turn);

        if (dy != 0f) _nudgedY = true;
        DragPosition = DragPosition with { Y = DragPosition.Y + dy };
        if (turn != Quaternion.Identity) DragRotation = Quaternion.Normalize(turn * DragRotation);
        JudgeDrag(build, info.Data, info.Parent, info.Floor);
    }

    /// <summary>
    /// Starts a keyboard nudge from the target's transform (<paramref name="position"/>, <paramref name="rotation"/>), as a drag starts.
    /// </summary>
    void BeginNudge(BuildMode build, Vector3 position, Quaternion rotation)
    {
        _nudging = true;
        _nudgedY = false;
        _dragOriginPos = position;
        _dragOriginRot = rotation;
        _dragOriginGhost = SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count
            ? build.BuildQueue[SelectedQueuedIndex]
            : null;
        DragPosition = position;
        DragRotation = rotation;
        DragFailure = PlacementFailure.None;
        DragRefusal = null;
        _dragFloor = null;
        _dragHull = null;
    }

    /// <summary>
    /// Finishes an active keyboard nudge gesture, committing once to the simulation/level editor with a single Undo/Redo entry.
    /// </summary>
    internal void CommitNudge(BuildMode build)
    {
        if (!_nudging) return;

        _nudging = false;
        bool yAdjusted = _nudgedY;
        _nudgedY = false;

        bool valid = DragFailure == PlacementFailure.None || player.LevelEditorPanel.LevelBuild;
        if (!valid)
        {
            RestoreOriginal(build);
            _dragOriginGhost = null;
            DragFailure = PlacementFailure.None;
            DragRefusal = null;
            return;
        }

        if (DragPosition == _dragOriginPos && DragRotation == _dragOriginRot)
        {
            _dragOriginGhost = null;
            return;
        }

        CommitTransform(build, playSound: false, yAdjusted: yAdjusted);
    }

    #endregion

    #region Direct Delete & Rendering Hooks

    /// <summary>
    /// Removes a specific queued ghost by index (triggered by its floating X button).
    /// </summary>
    public void DeleteQueued(BuildMode build, int index)
    {
        if (index < 0 || index >= build.BuildQueue.Count) return;

        var removed = build.BuildQueue[index];
        build.BuildQueue.RemoveAt(index);
        build.RecordQueueRemove(index, removed);
        if (SelectedQueuedIndex == index)
        {
            SelectedQueuedIndex = -1;
            ActiveAxis = GizmoAxis.None;
        }
        else if (SelectedQueuedIndex > index)
        {
            SelectedQueuedIndex--;
        }

        player.InterfaceSounds.Sound("Building_Undo");
    }

    /// <summary>
    /// Removes or dismantles an already-placed player building or furniture piece (triggered by its floating X button). In Level Editor mode the
    /// building is removed immediately via <see cref="Editor.LevelEditorServices.ClearPlayerBuilding"/>; in normal build mode furniture cancels or
    /// dismantles through the simulation. The first deletion in a build mode session asks for confirmation first.
    /// </summary>
    public void DeleteFurniture(BuildMode build, string siteId)
    {
        bool adminEditor = player.LevelEditorPanel.LevelBuild && player.Session.MayCheat;
        if (FindSite(siteId) is not { LevelPlacement: null } site || (!adminEditor && site.Owner != player.Viewer.Faction)) return;
        if (player.LevelEditorPanel.LevelBuild && player.LevelEditorPanel.Services?.ClearPlayerBuilding is null) return;

        ConfirmFirstDelete(() => PerformDeleteFurniture(siteId));
    }

    /// <summary>
    /// Removes a session-placed level-editor building (triggered by its floating X button in Level Editor Buildings mode). The first deletion in a
    /// build mode session asks for confirmation first.
    /// </summary>
    public void DeleteLevelBuilding(string key)
    {
        if (player.LevelEditorPanel.Services?.Clear is null || FindLevelPlacement(key) is null) return;

        ConfirmFirstDelete(() => PerformDeleteLevelBuilding(key));
    }

    /// <summary>
    /// Runs <paramref name="delete"/> immediately once a deletion has been confirmed in this build mode session, or asks "Are you sure?" first.
    /// </summary>
    void ConfirmFirstDelete(Action delete)
    {
        if (_deleteConfirmed)
        {
            delete();
            return;
        }

        player.Confirm("Delete", "Are you sure?", () =>
        {
            _deleteConfirmed = true;
            delete();
        });
    }

    /// <summary>
    /// Removes or dismantles a validated already-placed player building or furniture piece.
    /// </summary>
    void PerformDeleteFurniture(string siteId)
    {
        bool adminEditor = player.LevelEditorPanel.LevelBuild && player.Session.MayCheat;
        if (FindSite(siteId) is not { LevelPlacement: null } site || (!adminEditor && site.Owner != player.Viewer.Faction)) return;

        if (player.LevelEditorPanel.LevelBuild && player.LevelEditorPanel.Services?.ClearPlayerBuilding is { } clearPlayer)
        {
            if (!clearPlayer(site.Id)) return;
            if (player.BuildingSelection.Selected?.SiteId == site.Id) player.BuildingSelection.SetBuilding(null);
        }
        else
        {
            bool nothingDelivered = !site.Complete && site.Materials.All(m => m.Delivered <= 0f);
            if (nothingDelivered)
                player.Say(new CancelSite(site.Id) { Tick = player.Session.CommandTick });
            else
                player.Say(new ConfirmDismantle(site.Id) { Tick = player.Session.CommandTick });
        }

        if (SelectedSiteId == site.Id)
        {
            SelectedSiteId = null;
            ActiveAxis = GizmoAxis.None;
        }

        if (HoveredSiteId == site.Id) HoveredSiteId = null;
        player.InterfaceSounds.Sound("Building_Undo");
    }

    /// <summary>
    /// Removes a validated session-placed level-editor building.
    /// </summary>
    void PerformDeleteLevelBuilding(string key)
    {
        if (player.LevelEditorPanel.Services?.Clear(key) != true) return;
        if (SelectedLevelKey == key)
        {
            SelectedLevelKey = null;
            ActiveAxis = GizmoAxis.None;
        }

        if (HoveredLevelKey == key) HoveredLevelKey = null;
        player.InterfaceSounds.Sound("Building_Undo");
    }

    /// <summary>
    /// Adds a live ghost preview for an already-placed building, furniture piece, or session-placed level building while it is being dragged with
    /// the gizmo (preserving ruined state, interiors, layout furniture and rigidly carried child sites).
    /// </summary>
    public void AppendDragGhost(BuildMode build, List<WorldObjectRenderer.GhostDraw> draws)
    {
        if (!Previewing || build.Services is not { } host) return;

        var state = DragFailure == PlacementFailure.None || player.LevelEditorPanel.LevelBuild
            ? WorldObjectRenderer.GhostState.Valid
            : WorldObjectRenderer.GhostState.Invalid;
        if (SelectedSiteId is { } siteId && FindSite(siteId) is { } site)
        {
            AppendSiteGhost(host, site, DragPosition, DragRotation, state, draws, moving: true);
            return;
        }

        if (SelectedLevelKey is { } levelKey && FindLevelPlacement(levelKey) is { } level)
        {
            var parts = player.LevelEditorPanel.Services?.PreviewBuilding?.Invoke(level.Key, DragPosition)
                ?? host.PreviewPartsAt(level.BuildingId, Vector3.Zero);
            draws.Add(new(parts, BuildMode.World(DragPosition, DragRotation), state));
        }
    }

    /// <summary>
    /// Appends ghost draws for non-level <paramref name="site"/> (with its interior or ruined state) and any child sites parented inside it,
    /// transformed rigidly to <paramref name="position"/> and <paramref name="rotation"/>. While it is <paramref name="moving"/> its random parts
    /// stay the same (<see cref="BuildServices.PreviewPartsAt"/>).
    /// </summary>
    internal void AppendSiteGhost(BuildServices host, BuildingSnapshot site, Vector3 position, Quaternion rotation,
        WorldObjectRenderer.GhostState state, List<WorldObjectRenderer.GhostDraw> draws, bool moving = false)
    {
        var parts = host.PreviewPartsAt(site.Record, moving ? site.Position : position, site.Destroyed);
        draws.Add(new(parts, BuildMode.World(position, rotation), state));

        var oldRot = site.Rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(site.Rotation) : Quaternion.Identity;
        var nextRot = rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
        var deltaRot = Quaternion.Normalize(nextRot * Quaternion.Inverse(oldRot));
        var visited = new HashSet<string>(StringComparer.Ordinal) { site.Id };
        var frontier = new Queue<string>();
        frontier.Enqueue(site.Id);
        var all = player.Session.CurrentSnapshot.Buildings;
        while (frontier.Count > 0)
        {
            string parentId = frontier.Dequeue();
            foreach (var child in all)
            {
                if (child.LevelPlacement is not null || child.Hibernated || child.Stowed || child.Carrier is not null) continue;
                if (!string.Equals(child.Parent, parentId, StringComparison.Ordinal) || !visited.Add(child.Id)) continue;

                var childPos = position + Vector3.Transform(child.Position - site.Position, deltaRot);
                var childRot = child.Rotation.LengthSquared() > 1e-6f
                    ? Quaternion.Normalize(deltaRot * Quaternion.Normalize(child.Rotation))
                    : deltaRot;
                var childParts = host.PreviewPartsAt(child.Record, moving ? child.Position : childPos, child.Destroyed);
                draws.Add(new(childParts, BuildMode.World(childPos, childRot), state));
                frontier.Enqueue(child.Id);
            }
        }
    }

    /// <summary>
    /// Returns outline descriptors for the selected and hovered placed buildings/furniture in Meitou build mode.
    /// </summary>
    public void AddOutlines(BuildMode build, List<(string Key, float Floor, Vector4 Colour)> outlines)
    {
        if (!build.Active || !player.NativeMeitouHud) return;

        if (SelectedSiteId is { } selId && FindSite(selId) is { } sel)
            outlines.Add((sel.Id, sel.Position.Y, SelectedFurnitureOutline));
        else if (SelectedLevelKey is { } selKey && FindLevelPlacement(selKey) is { } selLevel)
            outlines.Add((selLevel.Key, WorldPositionOf(selLevel).Y, SelectedFurnitureOutline));

        if (HoveredSiteId is { } hovId && hovId != SelectedSiteId && FindSite(hovId) is { } hov)
            outlines.Add((hov.Id, hov.Position.Y, HoveredFurnitureOutline));
        else if (HoveredLevelKey is { } hovKey && hovKey != SelectedLevelKey && FindLevelPlacement(hovKey) is { } hovLevel)
            outlines.Add((hovLevel.Key, WorldPositionOf(hovLevel).Y, HoveredFurnitureOutline));
    }

    /// <summary>
    /// Returns the world-space transform and metadata of the currently selected gizmo target (null when nothing is selected).
    /// </summary>
    public (Vector3 Position, Quaternion Rotation, BuildingBuildData Data, string? Parent, int Floor, Vector3 BoundsSize)? TargetInfo(
        BuildMode build)
    {
        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count)
        {
            var q = build.BuildQueue[SelectedQueuedIndex];
            var pos = Previewing ? DragPosition : q.Position;
            var rot = Previewing ? DragRotation : q.Rotation;
            return (pos, rot, q.Building, q.Parent, q.Floor, build.BoundsSizeOf(q.Building));
        }

        if (SelectedSiteId is { } siteId && FindSite(siteId) is { } site && build.DataOf(site.Record) is { } data)
        {
            var pos = Previewing ? DragPosition : site.Position;
            var rot = Previewing ? DragRotation : site.Rotation;
            return (pos, rot, data, site.Parent, site.Floor, build.BoundsSizeOf(data));
        }

        if (SelectedLevelKey is { } levelKey && FindLevelPlacement(levelKey) is { } level && build.DataOf(level.BuildingId) is { } levelData)
        {
            var pos = Previewing ? DragPosition : WorldPositionOf(level);
            var rot = Previewing ? DragRotation : level.Rotation;
            return (pos, rot, levelData, null, 0, build.BoundsSizeOf(levelData));
        }

        return null;
    }

    /// <summary>
    /// Computes a world-space shoulder anchor for a floating delete button close to an item at <paramref name="position"/> (clamped so large
    /// buildings never push the button far out into empty space).
    /// </summary>
    public Vector3 DeleteAnchor(Vector3 position, Vector3 boundsSize, Vector3 cameraRight)
    {
        float height = Math.Clamp(boundsSize.Y * 0.55f, 5f, 36f);
        float radius = Math.Clamp(MathF.Max(boundsSize.X, boundsSize.Z) * 0.26f, 4f, 22f);
        return position + new Vector3(0f, height, 0f) + cameraRight * radius;
    }

    /// <summary>
    /// Picks the nearest movable placed target (player building/furniture or, in Level Editor mode, session-placed level building) along
    /// <paramref name="ray"/>, comparing ray hit distances so whichever sits closer to the camera wins.
    /// </summary>
    (BuildingSnapshot? Site, BuildingPlacement? Level) PickNearestTarget(BuildMode build, Vector2 pixel, (Vector3 Origin, Vector3 Direction) ray)
    {
        BuildingSnapshot? site = null;
        float siteT = float.MaxValue;
        if (build.PickPieceAt(pixel) is { } siteHit && IsMovableFurniture(build, siteHit.Site))
            (site, siteT) = (siteHit.Site, siteHit.T);

        BuildingPlacement? level = null;
        if (player.LevelEditorPanel.LevelBuild)
        {
            var (ground, terrain) = player.Picking.PickReach(ray.Origin, ray.Direction, 6000f);
            float maxT = MathF.Min(ground, siteT);
            if (player.LevelEditorPanel.PickAddedLevelBuilding(ray, maxT, terrain) is { } levelHit)
            {
                site = null;
                level = levelHit.Placement;
            }
        }

        return (site, level);
    }

    /// <summary>
    /// Picks the movable player-owned building or furniture piece under <paramref name="pixel"/>, or null.
    /// </summary>
    public BuildingSnapshot? PickMovableFurniture(BuildMode build, Vector2 pixel)
    {
        if (build.PickSite(pixel) is not { } site) return null;
        return IsMovableFurniture(build, site) ? site : null;
    }

    /// <summary>
    /// Whether <paramref name="site"/> is a movable non-level site (not a level ruin, stowed, or carried; non-admins are limited to their own intact
    /// faction sites, while level-editor admins may also move town-owned, other-faction and ruined sites). Shared by
    /// <see cref="IsMovableFurniture"/> and <see cref="Editor.LevelTransformWindow"/>.
    /// </summary>
    internal static bool CanRelocateSite(BuildingSnapshot site, int viewerFaction, bool admin = false) =>
        site.LevelPlacement is null && !site.Hibernated && !site.Stowed && site.Carrier is null
        && (admin || (!site.Destroyed && site.Owner == viewerFaction));

    /// <summary>
    /// Whether <paramref name="site"/> can be selected and moved with the gizmo: in normal build mode, only already-placed player furniture; in
    /// Level Editor Buildings mode, any already-placed player building (houses, towers, walls, gates, half-built sites, or furniture), plus
    /// town-owned, other-faction and ruined sites for admins.
    /// </summary>
    public bool IsMovableFurniture(BuildMode build, BuildingSnapshot site)
    {
        bool adminEditor = player.LevelEditorPanel.LevelBuild && player.Session.MayCheat;
        if (!CanRelocateSite(site, player.Viewer.Faction, adminEditor)) return false;
        if (build.DataOf(site.Record) is not { } data) return false;
        return player.LevelEditorPanel.LevelBuild || IsFurnitureRecord(data, site.Parent);
    }

    /// <summary>
    /// Whether <paramref name="data"/> / <paramref name="parent"/> counts as furniture (eligible for normal build mode's gizmo and indoor floor
    /// re-parenting). The one shared check used by both <see cref="BuildGizmo"/> and <see cref="BuildMode.JudgeGizmoPosition"/>.
    /// </summary>
    internal static bool IsFurnitureRecord(BuildingBuildData data, string? parent) =>
        data.IsInteriorFurniture || data.IsExteriorFurniture || parent is not null;

    /// <summary>
    /// Finds a session-placed level-editor building by placement key.
    /// </summary>
    public BuildingPlacement? FindLevelPlacement(string key) =>
        player.LevelEditorPanel.Services?.Added().FirstOrDefault(b => string.Equals(b.Key, key, StringComparison.Ordinal));

    /// <summary>
    /// World-space position of a session-placed level building (using its stored absolute <see cref="BuildingPlacement.WorldY"/> when set).
    /// </summary>
    public Vector3 WorldPositionOf(BuildingPlacement placement) =>
        new(placement.Position.X, placement.WorldY ?? (player.Ground(placement.Position.X, placement.Position.Z) + placement.Position.Y),
            placement.Position.Z);

    /// <summary>
    /// Finds a building site by id in the latest snapshot.
    /// </summary>
    public BuildingSnapshot? FindSite(string id)
    {
        foreach (var b in player.Session.CurrentSnapshot.Buildings)
            if (string.Equals(b.Id, id, StringComparison.Ordinal)) return b;
        return null;
    }

    #endregion

    #region Math Helpers

    /// <summary>
    /// Unit direction vector for <paramref name="axis"/> in the active drag's coordinate frame.
    /// </summary>
    Vector3 AxisVector(GizmoAxis axis)
    {
        var (x, y, z) = TranslationAxes(_dragGrid, _dragFrame);
        return axis switch
        {
            GizmoAxis.X => x,
            GizmoAxis.Y => y,
            GizmoAxis.Z => z,
            _ => Vector3.Zero,
        };
    }

    /// <summary>
    /// Parameter <c>t</c> along the world axis line <c>origin + axis * t</c> closest to the camera ray <c>(rayOrigin, rayDir)</c>.
    /// </summary>
    static float ClosestParamOnAxis(Vector3 origin, Vector3 axis, Vector3 rayOrigin, Vector3 rayDir)
    {
        var w0 = origin - rayOrigin;
        float b = Vector3.Dot(axis, rayDir);
        float d = Vector3.Dot(axis, w0);
        float e = Vector3.Dot(rayDir, w0);
        float denom = 1f - b * b;
        return MathF.Abs(denom) > 1e-5f ? (b * e - d) / denom : 0f;
    }

    #endregion
}
