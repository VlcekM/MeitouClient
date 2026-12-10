using System.Numerics;
using Meitou.Data.Gameplay.Construction;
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
    /// World +X axis (red).
    /// </summary>
    X,

    /// <summary>
    /// World +Y axis (green, vertical).
    /// </summary>
    Y,

    /// <summary>
    /// World +Z axis (blue).
    /// </summary>
    Z,

    /// <summary>
    /// Horizontal X/Z plane handle (center dot: moves freely along X and Z while keeping Y locked).
    /// </summary>
    XZ,

    /// <summary>
    /// Horizontal rotation ring (brass): turns the target about +Y, following the cursor round its pivot.
    /// </summary>
    Yaw,
}

/// <summary>
/// Interactive 3D translation gizmo, precision mode, and direct deletion state for Meitou build mode: lets the player select any queued ghost
/// or already-placed player furniture piece, drag it along X/Y/Z with optional precision snapping (0.1 m), rotate it, or remove it via its
/// floating delete button.
/// </summary>
internal sealed class BuildGizmo(PlayerInterface player)
{
    #region Constants & State

    /// <summary>
    /// Default world-unit snap increment for the building grid (10 Kenshi units = 1 m).
    /// </summary>
    public const float DefaultGridUnits = 10f;

    /// <summary>
    /// Movement and rotation speed multiplier while precision mode is active (slows smoothly without snapping).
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
    /// Whether gizmo/edit mode was explicitly toggled on via the Actions plate (clears any held building so queued ghosts and placed furniture can
    /// be clicked and translated directly).
    /// </summary>
    public bool GizmoMode { get; private set; }

    /// <summary>
    /// Whether the user toggled precision mode on via the bottom-right button (Shift also activates precision while held; slows movement only).
    /// </summary>
    public bool PrecisionToggled { get; set; }

    /// <summary>
    /// Whether the user toggled Grid Snap and the world building grid overlay on via the Actions plate option.
    /// </summary>
    public bool GridSnapToggled { get; set; }

    /// <summary>
    /// Index of the selected queued ghost in <see cref="BuildMode.BuildQueue"/>, or -1 when none is selected.
    /// </summary>
    public int SelectedQueuedIndex { get; private set; } = -1;

    /// <summary>
    /// Instance id of the selected already-placed player furniture piece, or null when none is selected.
    /// </summary>
    public string? SelectedSiteId { get; private set; }

    /// <summary>
    /// Instance id of the movable player furniture piece currently under the mouse cursor, or null.
    /// </summary>
    public string? HoveredSiteId { get; private set; }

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
    /// Initial intersection point on the horizontal plane when starting a center-dot <see cref="GizmoAxis.XZ"/> drag.
    /// </summary>
    Vector3 _dragStartPlaneHit;

    /// <summary>
    /// Cursor bearing round the pivot at the last <see cref="GizmoAxis.Yaw"/> drag update (radians; null until the cursor is clear of the pivot).
    /// </summary>
    float? _dragLastCursorAngle;

    /// <summary>
    /// Unsnapped turn accumulated during the current <see cref="GizmoAxis.Yaw"/> drag (radians).
    /// </summary>
    float _dragRawYaw;

    /// <summary>
    /// Turn applied so far by the current <see cref="GizmoAxis.Yaw"/> drag, after Grid Snap (radians, for the live readout).
    /// </summary>
    public float DragYawRadians { get; private set; }

    /// <summary>
    /// Signed displacement vector in world units during the current drag (for live UI readout).
    /// </summary>
    public Vector3 DragDeltaVector { get; private set; }

    /// <summary>
    /// True while the current drag is clamped by <see cref="PlayerInterface.LimitBuildMoveDistance"/>.
    /// </summary>
    public bool MoveLimitReached { get; private set; }

    /// <summary>
    /// Signed displacement along <see cref="ActiveAxis"/> in world units during the current drag (for live UI delta readout).
    /// </summary>
    public float DragDeltaUnits { get; private set; }

    /// <summary>
    /// Whether a gizmo target (queued ghost or placed furniture) is currently selected.
    /// </summary>
    public bool HasSelection => SelectedQueuedIndex >= 0 || SelectedSiteId is not null;

    /// <summary>
    /// Whether an axis drag is currently in progress.
    /// </summary>
    public bool Dragging => ActiveAxis != GizmoAxis.None;

    /// <summary>
    /// Whether precision mode is active (either toggled on or Shift held). Precision slows movement smoothly without snapping.
    /// </summary>
    public bool IsPrecision(bool shiftHeld) => PrecisionToggled || shiftHeld;

    /// <summary>
    /// Whether world grid snapping and the building grid overlay are enabled.
    /// </summary>
    public bool IsGridSnap => GridSnapToggled;

    /// <summary>
    /// Active grid cell size in world units (10 units = 1 m) matched to camera distance from <paramref name="anchor"/> and
    /// <paramref name="precision"/>, shared identically by placement snapping, gizmo axis snapping, and the drawn world grid overlay.
    /// </summary>
    public float GridStepFor(Vector3 anchor, bool precision)
    {
        float dist = Vector3.Distance(player.Eye, anchor);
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
    /// Snaps <paramref name="value"/> to the grid increment <paramref name="step"/>.
    /// </summary>
    public static float SnapAxis(float value, float step) => MathF.Round(value / step) * step;

    /// <summary>
    /// Snaps <paramref name="position"/> horizontally (X and Z) onto the grid increment <paramref name="step"/>, preserving Y.
    /// </summary>
    public static Vector3 SnapHorizontal(Vector3 position, float step) => new(SnapAxis(position.X, step), position.Y, SnapAxis(position.Z, step));

    /// <summary>
    /// Snaps an angle in radians to multiples of <paramref name="stepDegrees"/> degrees.
    /// </summary>
    public static float SnapAngle(float radians, float stepDegrees)
    {
        float stepRad = stepDegrees * (MathF.PI / 180f);
        return MathF.Round(radians / stepRad) * stepRad;
    }

    /// <summary>
    /// World point the gizmo handles sit on for a target at <paramref name="position"/>: lifted into the visual centre of the item.
    /// </summary>
    public static Vector3 HandleOrigin(Vector3 position, Vector3 boundsSize) => position + new Vector3(0f, MathF.Max(3f, boundsSize.Y * 0.35f), 0f);

    #endregion

    #region Selection & Lifecycle

    /// <summary>
    /// Clears all selection, hover, and drag state (called when build mode opens or closes).
    /// </summary>
    public void Reset()
    {
        GizmoMode = false;
        SelectedQueuedIndex = -1;
        SelectedSiteId = null;
        HoveredSiteId = null;
        ActiveAxis = GizmoAxis.None;
        HoveredAxis = GizmoAxis.None;
        DragDeltaUnits = 0f;
        DragDeltaVector = Vector3.Zero;
        MoveLimitReached = false;
        _siteMoveOrigins.Clear();
        DragFailure = PlacementFailure.None;
        DragRefusal = null;
        _dragFloor = null;
        _dragHull = null;
    }

    /// <summary>
    /// Toggles Gizmo/Move mode from the Actions plate: turning it on clears any actively held new building and automatically attaches the gizmo
    /// to the most recently queued ghost if one exists.
    /// </summary>
    public void SetGizmoMode(BuildMode build, bool on)
    {
        if (on)
        {
            GizmoMode = true;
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
        GizmoMode = false;
        SelectedQueuedIndex = -1;
        SelectedSiteId = null;
        ActiveAxis = GizmoAxis.None;
        DragDeltaUnits = 0f;
    }

    /// <summary>
    /// Attempts to select a queued ghost or an already-placed player furniture piece under <paramref name="pixel"/>.
    /// </summary>
    public bool TrySelectAt(BuildMode build, Vector2 pixel)
    {
        if (!build.Active || !player.NativeMeitouHud || player.Ray(pixel) is not { } ray) return false;

        int queuedIdx = build.FindQueuedUnderRay(ray);
        if (queuedIdx >= 0)
        {
            GizmoMode = true;
            SelectedQueuedIndex = queuedIdx;
            SelectedSiteId = null;
            ActiveAxis = GizmoAxis.None;
            player.InterfaceSounds.Sound("General_Click");
            return true;
        }

        if (PickMovableFurniture(build, pixel) is { } site)
        {
            GizmoMode = true;
            SelectedSiteId = site.Id;
            SelectedQueuedIndex = -1;
            ActiveAxis = GizmoAxis.None;
            player.InterfaceSounds.Sound("General_Click");
            return true;
        }

        return false;
    }

    /// <summary>
    /// Updates gizmo selection validity, hovered movable furniture, active drag position, and keyboard rotation of the selected target.
    /// </summary>
    public void Update(BuildMode build, float dt, bool shiftHeld, bool pointerOverUi, float rotateInput)
    {
        if (!build.Active || !player.NativeMeitouHud)
        {
            HoveredSiteId = null;
            return;
        }

        // Validate indices against current queue and world snapshot.
        if (SelectedQueuedIndex >= build.BuildQueue.Count)
        {
            SelectedQueuedIndex = -1;
            ActiveAxis = GizmoAxis.None;
        }

        if (SelectedSiteId is not null && FindSite(SelectedSiteId) is null)
        {
            SelectedSiteId = null;
            ActiveAxis = GizmoAxis.None;
        }

        // Hover detection for movable player furniture when pointer is over the world.
        HoveredSiteId = !pointerOverUi && !Dragging && build.WallLine is null
            ? PickMovableFurniture(build, player.Mouse)?.Id
            : null;

        if (Dragging)
        {
            UpdateAxisDrag(build, player.Mouse, IsPrecision(shiftHeld), IsGridSnap);
            return;
        }

        // Keyboard rotation (< >) applies to the selected gizmo target when no live building is held.
        if (HasSelection && MathF.Abs(rotateInput) > 0.01f && dt > 0f)
        {
            float speed = BuildMode.RotateDegreesPerSecond * (IsPrecision(shiftHeld) ? PrecisionScale : 1f);
            float angle = rotateInput * speed * MathF.PI / 180f * dt;
            RotateSelected(build, angle);
        }
    }

    #endregion

    #region Axis Dragging

    /// <summary>
    /// Starts dragging the selected queued ghost or placed furniture along <paramref name="axis"/>.
    /// </summary>
    public bool BeginAxisDrag(BuildMode build, GizmoAxis axis, Vector2 mouse)
    {
        if (axis == GizmoAxis.None || !HasSelection || player.Ray(mouse) is not { } ray) return false;
        if (TargetInfo(build) is not { } info) return false;

        if (axis == GizmoAxis.XZ && !TryHitHorizontalPlane(ray, info.Position.Y, out _dragStartPlaneHit))
            return false;

        if (SelectedSiteId is { } siteId) _siteMoveOrigins.TryAdd(siteId, info.Position);

        ActiveAxis = axis;
        _dragOriginPos = info.Position;
        _dragOriginRot = info.Rotation;
        _dragOriginGhost = SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count
            ? build.BuildQueue[SelectedQueuedIndex]
            : null;
        DragPosition = info.Position;
        DragRotation = info.Rotation;
        DragDeltaUnits = 0f;
        DragDeltaVector = Vector3.Zero;
        DragYawRadians = 0f;
        _dragRawYaw = 0f;
        _dragLastCursorAngle = null;
        MoveLimitReached = false;
        DragFailure = PlacementFailure.None;
        DragRefusal = null;
        _dragFloor = null;
        _dragHull = null;

        if (axis is not (GizmoAxis.XZ or GizmoAxis.Yaw))
        {
            var axisDir = AxisVector(axis);
            _dragStartParam = ClosestParamOnAxis(_dragOriginPos, axisDir, ray.Origin, ray.Direction);
        }

        return true;
    }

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

        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count)
        {
            build.ReplaceQueuedTransform(SelectedQueuedIndex, DragPosition, DragRotation, _dragFloor, _dragHull);
            if (_dragOriginGhost is { } before && (DragPosition != _dragOriginPos || DragRotation != _dragOriginRot))
                build.RecordQueueMove(SelectedQueuedIndex, before, build.BuildQueue[SelectedQueuedIndex]);
            player.InterfaceSounds.Sound("Building_Place", "Building_Place", _dragFloor is null ? "Outdoors" : "Indoors");
        }
        else if (SelectedSiteId is { } siteId && FindSite(siteId) is { } site)
        {
            int floor = _dragFloor?.Floor ?? site.Floor;
            string? parent = _dragFloor?.Parent ?? site.Parent;
            if (DragPosition != site.Position || DragRotation != site.Rotation || floor != site.Floor || parent != site.Parent)
            {
                build.RecordSiteMove(site.Id, site.Position, site.Rotation, site.Floor, site.Parent, site.Outside,
                    DragPosition, DragRotation, floor, parent, site.Outside);
            }

            player.Say(new MoveBuilding(site.Id, DragPosition, DragRotation, floor, parent, site.Outside)
            {
                Tick = player.Session.CommandTick,
            });
            player.InterfaceSounds.Sound("Building_Place", "Building_Place", parent is null ? "Outdoors" : "Indoors");
        }

        _dragOriginGhost = null;
        MoveLimitReached = false;
        DragFailure = PlacementFailure.None;
        DragRefusal = null;
    }

    /// <summary>
    /// Updates <see cref="DragPosition"/> from the cursor ray projected onto <see cref="ActiveAxis"/> (or horizontal plane for
    /// <see cref="GizmoAxis.XZ"/>): Precision slows smoothly without snapping, Grid Snap locks onto the visible grid increment, and the optional
    /// half-building move limit clamps displacement from the building's original position.
    /// </summary>
    void UpdateAxisDrag(BuildMode build, Vector2 mouse, bool precision, bool gridSnap)
    {
        if (player.Ray(mouse) is not { } ray || TargetInfo(build) is not { } info) return;

        if (ActiveAxis == GizmoAxis.Yaw)
        {
            UpdateYawDrag(ray, info.BoundsSize, precision, gridSnap);
            JudgeDrag(build, info.Data, info.Parent, info.Floor);
            return;
        }

        Vector3 next;
        if (ActiveAxis == GizmoAxis.XZ)
        {
            if (!TryHitHorizontalPlane(ray, _dragOriginPos.Y, out var planeHit)) return;
            var deltaVec = (planeHit - _dragStartPlaneHit) with { Y = 0f };
            if (precision) deltaVec *= PrecisionScale;
            next = new Vector3(_dragOriginPos.X + deltaVec.X, _dragOriginPos.Y, _dragOriginPos.Z + deltaVec.Z);
            if (gridSnap) next = SnapHorizontal(next, GridStepFor(_dragOriginPos, precision));
        }
        else
        {
            var axisDir = AxisVector(ActiveAxis);
            float param = ClosestParamOnAxis(_dragOriginPos, axisDir, ray.Origin, ray.Direction);
            float delta = param - _dragStartParam;
            if (precision) delta *= PrecisionScale;

            next = _dragOriginPos + axisDir * delta;
            if (gridSnap)
            {
                float step = GridStepFor(_dragOriginPos, precision);
                next = ActiveAxis switch
                {
                    GizmoAxis.X => next with { X = SnapAxis(next.X, step) },
                    GizmoAxis.Y => next with { Y = SnapAxis(next.Y, step) },
                    GizmoAxis.Z => next with { Z = SnapAxis(next.Z, step) },
                    _ => next,
                };
            }
        }

        MoveLimitReached = false;
        if (player.LimitBuildMoveDistance && !player.LevelEditorPanel.LevelBuild
            && MoveLimitOrigin(build) is { } originAnchor)
        {
            next = ClampToHalfBuildingSize(next, originAnchor, info.BoundsSize, out bool clamped);
            MoveLimitReached = clamped;
        }

        DragDeltaVector = next - _dragOriginPos;
        DragDeltaUnits = ActiveAxis == GizmoAxis.XZ
            ? new Vector2(DragDeltaVector.X, DragDeltaVector.Z).Length()
            : Vector3.Dot(DragDeltaVector, AxisVector(ActiveAxis));
        DragPosition = next;
        JudgeDrag(build, info.Data, info.Parent, info.Floor);
    }

    /// <summary>
    /// Turns <see cref="DragRotation"/> about +Y by how far the cursor has swept round the target's handle origin on its horizontal plane (as the
    /// placement drag does): Precision slows the turn, Grid Snap locks it to 15° (5° with Precision). The position stays put.
    /// </summary>
    void UpdateYawDrag((Vector3 Origin, Vector3 Direction) ray, Vector3 boundsSize, bool precision, bool gridSnap)
    {
        var pivot = HandleOrigin(_dragOriginPos, boundsSize);
        if (TryHitHorizontalPlane(ray, pivot.Y, out var hit))
        {
            float dx = hit.X - pivot.X;
            float dz = hit.Z - pivot.Z;
            if (dx * dx + dz * dz >= 1.5f * 1.5f)
            {
                float angle = MathF.Atan2(dx, dz);
                if (_dragLastCursorAngle is { } prev)
                {
                    float step = BuildMode.WrapAngle(angle - prev);
                    _dragRawYaw += precision ? step * PrecisionScale : step;
                }

                _dragLastCursorAngle = angle;
            }
        }

        DragYawRadians = gridSnap ? SnapAngle(_dragRawYaw, precision ? 5f : 15f) : _dragRawYaw;
        DragRotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, DragYawRadians) * _dragOriginRot);
        DragPosition = _dragOriginPos;
    }

    /// <summary>
    /// Judges the dragged transform (<see cref="DragPosition"/>, <see cref="DragRotation"/>) for placement and moves a queued ghost along with it.
    /// </summary>
    void JudgeDrag(BuildMode build, BuildingBuildData data, string? parent, int floor)
    {
        var check = build.JudgeGizmoPosition(data, DragPosition, DragRotation, parent, floor, SelectedSiteId, SelectedQueuedIndex);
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
    /// Clamps <paramref name="candidate"/> to at most half the building's horizontal and vertical size from <paramref name="anchor"/>.
    /// </summary>
    static Vector3 ClampToHalfBuildingSize(Vector3 candidate, Vector3 anchor, Vector3 boundsSize, out bool clamped)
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

        float dy = candidate.Y - anchor.Y;
        float clampedY = Math.Clamp(dy, -maxY, maxY);
        if (MathF.Abs(clampedY - dy) > 1e-4f) clamped = true;

        return new Vector3(anchor.X + horiz.X, anchor.Y + clampedY, anchor.Z + horiz.Y);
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
    /// Rotates the currently selected queued ghost or placed furniture piece about +Y by <paramref name="radians"/>.
    /// </summary>
    void RotateSelected(BuildMode build, float radians)
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, radians);
        if (SelectedQueuedIndex >= 0 && SelectedQueuedIndex < build.BuildQueue.Count)
        {
            var q = build.BuildQueue[SelectedQueuedIndex];
            var nextRot = Quaternion.Normalize(turn * q.Rotation);
            build.ReplaceQueuedTransform(SelectedQueuedIndex, q.Position, nextRot, floor: null, hull: null);
        }
        else if (SelectedSiteId is { } siteId && FindSite(siteId) is { } site)
        {
            var nextRot = Quaternion.Normalize(turn * site.Rotation);
            player.Say(new MoveBuilding(site.Id, site.Position, nextRot, site.Floor, site.Parent, site.Outside)
            {
                Tick = player.Session.CommandTick,
            });
        }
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
    /// Removes or dismantles an already-placed player furniture piece (triggered by its floating X button).
    /// </summary>
    public void DeleteFurniture(BuildMode build, string siteId)
    {
        if (FindSite(siteId) is not { LevelPlacement: null } site || site.Owner != player.Session.World.Player.Faction) return;

        bool nothingDelivered = !site.Complete && site.Materials.All(m => m.Delivered <= 0f);
        if (nothingDelivered)
            player.Say(new CancelSite(site.Id) { Tick = player.Session.CommandTick });
        else
            player.Say(new ConfirmDismantle(site.Id) { Tick = player.Session.CommandTick });

        if (SelectedSiteId == site.Id)
        {
            SelectedSiteId = null;
            ActiveAxis = GizmoAxis.None;
        }

        if (HoveredSiteId == site.Id) HoveredSiteId = null;
        player.InterfaceSounds.Sound("Building_Undo");
    }

    /// <summary>
    /// Adds a live ghost preview for an already-placed furniture piece while it is being dragged with the gizmo.
    /// </summary>
    public void AppendDragGhost(BuildMode build, List<WorldObjectRenderer.GhostDraw> draws)
    {
        if (!Dragging || SelectedSiteId is null || build.Services is not { } host) return;
        if (FindSite(SelectedSiteId) is not { } site) return;

        var state = DragFailure == PlacementFailure.None || player.LevelEditorPanel.LevelBuild
            ? WorldObjectRenderer.GhostState.Valid
            : WorldObjectRenderer.GhostState.Invalid;
        draws.Add(new(host.Parts(site.Record), BuildMode.World(DragPosition, DragRotation), state));
    }

    /// <summary>
    /// Returns outline descriptors for the selected and hovered placed furniture pieces in Meitou build mode.
    /// </summary>
    public void AddOutlines(BuildMode build, List<(string Key, float Floor, Vector4 Colour)> outlines)
    {
        if (!build.Active || !player.NativeMeitouHud) return;

        if (SelectedSiteId is { } selId && FindSite(selId) is { } sel)
            outlines.Add((sel.Id, sel.Position.Y, SelectedFurnitureOutline));

        if (HoveredSiteId is { } hovId && hovId != SelectedSiteId && FindSite(hovId) is { } hov)
            outlines.Add((hov.Id, hov.Position.Y, HoveredFurnitureOutline));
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
            var pos = Dragging ? DragPosition : q.Position;
            var rot = Dragging ? DragRotation : q.Rotation;
            return (pos, rot, q.Building, q.Parent, q.Floor, build.BoundsSizeOf(q.Building));
        }

        if (SelectedSiteId is { } siteId && FindSite(siteId) is { } site && build.DataOf(site.Record) is { } data)
        {
            var pos = Dragging ? DragPosition : site.Position;
            var rot = Dragging ? DragRotation : site.Rotation;
            return (pos, rot, data, site.Parent, site.Floor, build.BoundsSizeOf(data));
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
    /// Picks the movable player-owned furniture piece under <paramref name="pixel"/>, or null.
    /// </summary>
    public BuildingSnapshot? PickMovableFurniture(BuildMode build, Vector2 pixel)
    {
        if (build.PickSite(pixel) is not { } site) return null;
        return IsMovableFurniture(build, site) ? site : null;
    }

    /// <summary>
    /// Whether <paramref name="site"/> is an already-placed player furniture piece that can be moved and deleted in Meitou build mode.
    /// </summary>
    public bool IsMovableFurniture(BuildMode build, BuildingSnapshot site)
    {
        if (site.LevelPlacement is not null || site.Destroyed || site.Stowed || site.Carrier is not null) return false;
        if (site.Owner != player.Session.World.Player.Faction) return false;
        if (build.DataOf(site.Record) is not { } data) return false;
        return data.IsInteriorFurniture || data.IsExteriorFurniture || site.Parent is not null;
    }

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
    /// Unit direction vector for <paramref name="axis"/>.
    /// </summary>
    public static Vector3 AxisVector(GizmoAxis axis) => axis switch
    {
        GizmoAxis.X => Vector3.UnitX,
        GizmoAxis.Y => Vector3.UnitY,
        GizmoAxis.Z => Vector3.UnitZ,
        _ => Vector3.Zero,
    };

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
