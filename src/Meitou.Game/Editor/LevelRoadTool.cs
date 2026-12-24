using System.Globalization;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui;

namespace Meitou.Game.Editor;

/// <summary>
/// Interactive pointer tool and 3D-projected overlay renderer for the level editor's Roads tab and Foliage removal mode
/// (docs/game/level-editor.md; matching the original's <c>FUN_140770a60</c>, <c>FUN_14045c170</c> and <c>FUN_1404606c0</c>).
/// </summary>
sealed class LevelRoadTool(PlayerInterface player, LevelEditorPanel panel)
{
    #region Constants and state

    /// <summary>
    /// Pointer states matching the original's road tool (<c>FUN_140770a60</c>: 1 idle, 2 ground/box, 5 road pressed, 3 dragging, 4 drawing).
    /// </summary>
    enum RoadState { Idle, GroundPressed, RoadPressed, Dragging, Drawing }

    /// <summary>
    /// Maximum world distance from the camera at which road ribbons and foliage discs are drawn.
    /// </summary>
    const float DrawRange = 12000;

    /// <summary>
    /// Squared pointer move in pixels before a road press becomes a point drag (the original's 10, ~3.2 px).
    /// </summary>
    const float DragPixelsSq = 10;

    /// <summary>
    /// Maximum squared world distance from the pressed point to an existing road vertex before inserting a new vertex (the original's 3600 = 60²).
    /// </summary>
    const float SnapVertexSq = 3600;

    /// <summary>
    /// Minimum squared distance from a new road's start before the trailing point starts following the pointer (the original's 100 = 10²).
    /// </summary>
    const float StartFollowSq = 100;

    /// <summary>
    /// Maximum distance along a pointer ray when probing the ground.
    /// </summary>
    const float GroundReach = 25000;

    /// <summary>
    /// Road colours matching the original's <c>FUN_14045c170</c> (R, G, B, A).
    /// </summary>
    static readonly Vector4
        SelectedColour = Rgba(0xf0a040, 0.55f),
        LockedColour = Rgba(0x603020, 0.45f),
        LockedHiddenColour = Rgba(0x401020, 0.40f),
        OwnedColour = Rgba(0x00cc50, 0.45f),
        OwnedHiddenColour = Rgba(0x407010, 0.40f),
        ModifiedColour = Rgba(0x4040ff, 0.45f),
        ModifiedHiddenColour = Rgba(0x202080, 0.40f),
        DefaultColour = Rgba(0xc0c0c0, 0.40f),
        DefaultHiddenColour = Rgba(0x505050, 0.35f),
        HoverCircleColour = new(1f, 1f, 1f, 0.9f),
        DiscColour = new(0.15f, 0.85f, 0.25f, 0.35f),
        DiscSelectedColour = new(0.95f, 0.72f, 0.25f, 0.50f),
        DiscBorderColour = new(0.25f, 1f, 0.35f, 0.85f),
        BoxFillColour = new(0.95f, 0.85f, 0.45f, 0.12f),
        BoxEdgeColour = new(0.95f, 0.85f, 0.45f, 0.85f);

    /// <summary>
    /// Hover hit on a road: the road, segment index, fraction along the road (0..1, snapped to 0 or 1 at ends) and world point.
    /// </summary>
    readonly record struct RoadHit(RoadDraftRoad Road, int Segment, float Fraction, Vector3 Point);

    /// <summary>
    /// Whether the Roads tab is active.
    /// </summary>
    internal bool Active { get; set; }

    /// <summary>
    /// Whether Foliage removal mode is active (otherwise road editing mode).
    /// </summary>
    internal bool FoliageMode { get; set; }

    /// <summary>
    /// Currently selected roads.
    /// </summary>
    internal List<RoadDraftRoad> SelectedRoads { get; } = [];

    /// <summary>
    /// Currently selected foliage disc (null when none).
    /// </summary>
    internal RoadDraftDisc? SelectedDisc { get; private set; }

    /// <summary>
    /// Current pointer state in road mode.
    /// </summary>
    RoadState _state = RoadState.Idle;

    /// <summary>
    /// Pointer position where the left button was pressed.
    /// </summary>
    Vector2 _pressPixel;

    /// <summary>
    /// Whether a box-select drag is active on empty ground.
    /// </summary>
    bool _boxSelecting;

    /// <summary>
    /// Pressed segment index and fraction along the road for drag/split decisions.
    /// </summary>
    int _activePoint;

    /// <summary>
    /// Fraction along the pressed road when the button went down.
    /// </summary>
    float _pressFraction;

    /// <summary>
    /// Currently hovered road (refreshed every frame).
    /// </summary>
    RoadHit? _hover;

    /// <summary>
    /// Whether a foliage disc is currently being dragged (sizing or moving).
    /// </summary>
    bool _draggingDisc;

    /// <summary>
    /// Host road service; null on a server's client.
    /// </summary>
    LevelEditorRoads? Roads => panel.Services?.Roads;

    #endregion

    #region Lifecycle

    /// <summary>
    /// Resets interaction state and selection (e.g. on closing the Navigation window or replacing the world).
    /// </summary>
    internal void Reset()
    {
        CancelInProgress();
        SelectedRoads.Clear();
        SelectedDisc = null;
        Active = false;
        FoliageMode = false;
        _hover = null;
    }

    /// <summary>
    /// Cancels an active road draw, point drag or disc drag without clearing the selection.
    /// </summary>
    internal void CancelInProgress()
    {
        if (_state == RoadState.Drawing && SelectedRoads.Count > 0) StopDrawing();
        _state = RoadState.Idle;
        _boxSelecting = false;
        _draggingDisc = false;
    }

    /// <summary>
    /// Replaces the current road selection with <paramref name="road"/> alone (or clears it when null).
    /// </summary>
    internal void SelectSingle(RoadDraftRoad? road)
    {
        SelectedRoads.Clear();
        if (road is not null) SelectedRoads.Add(road);
    }

    /// <summary>
    /// Per-frame update: refreshes hover and updates the live trailing point while drawing.
    /// </summary>
    internal void Update()
    {
        if (!Active || Roads?.Draft is null)
        {
            _hover = null;
            return;
        }

        if (FoliageMode)
        {
            _hover = null;
            return;
        }

        UpdateHover(player.Mouse);
        if (_state == RoadState.Drawing && SelectedRoads.Count > 0) UpdateDrawingTail(player.Mouse);
    }

    #endregion

    #region Input: Roads and Discs

    /// <summary>
    /// Left button press in the world while the Roads tab is active; returns true if handled.
    /// </summary>
    internal bool Press(Vector2 p, bool shift)
    {
        if (!Active || Roads?.Draft is not { } draft) return false;

        if (FoliageMode) return PressDisc(draft, p);

        UpdateHover(p);
        var ground = GroundAt(p);
        if (_state == RoadState.Drawing) return ClickWhileDrawing(draft, ground);

        if (ground is null && _hover is null) return false;

        _pressPixel = p;
        _boxSelecting = false;
        if (_hover is { } hit)
        {
            SelectSingle(hit.Road);
            _activePoint = hit.Segment;
            _pressFraction = hit.Fraction;
            _state = RoadState.RoadPressed;
            AnnounceSelection(hit);
            return true;
        }

        SelectedRoads.Clear();
        _state = RoadState.GroundPressed;
        return true;
    }

    /// <summary>
    /// Pointer move while the Roads tab is active; returns true if handled.
    /// </summary>
    internal bool Move(Vector2 p, bool shift)
    {
        if (!Active || Roads?.Draft is not { } draft) return false;

        if (FoliageMode) return MoveDisc(draft, p, shift);

        if (_state == RoadState.GroundPressed)
        {
            if (!_boxSelecting && Vector2.DistanceSquared(_pressPixel, p) > DragPixelsSq) _boxSelecting = true;
            if (_boxSelecting) SelectRoadsInBox(draft, _pressPixel, p);
            return true;
        }

        if (_state == RoadState.RoadPressed && SelectedRoads.Count > 0)
        {
            if (Vector2.DistanceSquared(_pressPixel, p) <= DragPixelsSq) return true;

            BeginPointDrag(SelectedRoads[0]);
            _state = RoadState.Dragging;
        }

        if (_state == RoadState.Dragging && SelectedRoads.Count > 0)
        {
            if (GroundAt(p) is { } pos) draft.MovePoint(SelectedRoads[0], _activePoint, pos);
            return true;
        }

        if (_state == RoadState.Drawing && SelectedRoads.Count > 0)
        {
            UpdateDrawingTail(p);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Left button release while the Roads tab is active; returns true if handled.
    /// </summary>
    internal bool Release(Vector2 p)
    {
        if (!Active || Roads?.Draft is not { } draft) return false;

        if (FoliageMode)
        {
            if (!_draggingDisc) return false;

            _draggingDisc = false;
            Roads.Commit();
            return true;
        }

        if (_state == RoadState.Dragging && SelectedRoads.Count > 0)
        {
            draft.FinishMovePoint(SelectedRoads[0], _activePoint);
            _state = RoadState.Idle;
            Roads.Commit();
            return true;
        }

        if (_state == RoadState.GroundPressed)
        {
            bool wasBox = _boxSelecting;
            _boxSelecting = false;
            if (wasBox)
            {
                _state = RoadState.Idle;
                return true;
            }

            if (GroundAt(p) is { } ground)
            {
                StartNewRoad(draft, null, ground);
                return true;
            }

            _state = RoadState.Idle;
            return true;
        }

        if (_state == RoadState.RoadPressed)
        {
            UpdateHover(p);
            if (_hover is { } hit)
            {
                StartNewRoad(draft, hit, hit.Point);
                return true;
            }

            if (GroundAt(p) is { } ground)
            {
                StartNewRoad(draft, null, ground);
                return true;
            }

            _state = RoadState.Idle;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Right button press in the world while the Roads tab is active; returns true if handled.
    /// </summary>
    internal bool RightPress(Vector2 p)
    {
        if (!Active || Roads?.Draft is not { } draft) return false;

        if (FoliageMode)
        {
            var target = SelectedDisc ?? (GroundAt(p) is { } g ? draft.PickDisc(g) : null);
            if (target is null) return false;

            RoadDraft.DeleteDisc(target);
            if (SelectedDisc == target) SelectedDisc = null;
            _draggingDisc = false;
            Roads.Commit();
            return true;
        }

        if (_state == RoadState.Dragging && SelectedRoads.Count > 0)
        {
            var road = SelectedRoads[0];
            if (_activePoint > 0 && _activePoint < road.Points.Count - 1)
            {
                bool erased = draft.RemoveInnerPoint(road, _activePoint);
                if (erased) SelectedRoads.Remove(road);
                _state = RoadState.Idle;
                Roads.Commit();
                return true;
            }

            return false;
        }

        if (_state == RoadState.Drawing && SelectedRoads.Count > 0)
        {
            StopDrawing();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Delete key: erases all selected roads (and merges 2-road junctions) or deletes the selected foliage disc.
    /// </summary>
    internal bool DeleteSelected()
    {
        if (!Active || Roads?.Draft is not { } draft) return false;

        if (FoliageMode)
        {
            if (SelectedDisc is null) return false;

            RoadDraft.DeleteDisc(SelectedDisc);
            SelectedDisc = null;
            _draggingDisc = false;
            Roads.Commit();
            return true;
        }

        if (SelectedRoads.Count == 0) return false;

        foreach (var road in SelectedRoads.ToList()) draft.EraseRoad(road);
        draft.MergeAllEligible();
        SelectedRoads.Clear();
        _state = RoadState.Idle;
        Roads.Commit();
        return true;
    }

    /// <summary>
    /// Handles a left press in Foliage removal mode: picks an existing disc or creates one of radius 1.
    /// </summary>
    bool PressDisc(RoadDraft draft, Vector2 p)
    {
        if (GroundAt(p) is not { } ground) return false;

        SelectedDisc = draft.PickDisc(ground) ?? draft.CreateDisc(ground);
        _draggingDisc = true;
        return true;
    }

    /// <summary>
    /// Handles pointer movement while holding a foliage disc: Shift moves it, otherwise sets radius to XZ distance.
    /// </summary>
    bool MoveDisc(RoadDraft draft, Vector2 p, bool shift)
    {
        if (!_draggingDisc || SelectedDisc is null || GroundAt(p) is not { } ground) return false;

        if (shift)
        {
            SelectedDisc.Position = ground;
        }
        else
        {
            float dx = ground.X - SelectedDisc.Position.X, dz = ground.Z - SelectedDisc.Position.Z;
            SelectedDisc.Radius = MathF.Max(1f, MathF.Sqrt(dx * dx + dz * dz));
        }

        SelectedDisc.Changed = true;
        return true;
    }

    /// <summary>
    /// Begins dragging a point on <paramref name="road"/>: snaps to either endpoint of the pressed segment if within 60 units, else inserts a new
    /// point at the pressed fraction.
    /// </summary>
    void BeginPointDrag(RoadDraftRoad road)
    {
        if (_activePoint >= road.Points.Count - 1)
        {
            _activePoint = road.Points.Count - 1;
            return;
        }

        var hitPos = RoadDraft.PointAt(road, _pressFraction);
        if (Vector3.DistanceSquared(hitPos, road.Points[_activePoint]) <= SnapVertexSq) return;

        _activePoint++;
        if (_activePoint < road.Points.Count && Vector3.DistanceSquared(hitPos, road.Points[_activePoint]) <= SnapVertexSq) return;

        RoadDraft.InsertPoint(road, _activePoint, hitPos);
    }

    /// <summary>
    /// Starts a new road at <paramref name="at"/> (joining <paramref name="hit"/>'s junction or splitting it if hovered).
    /// </summary>
    void StartNewRoad(RoadDraft draft, RoadHit? hit, Vector3 at)
    {
        float width = SelectedRoads.Count > 0 ? SelectedRoads[0].Width : RoadDraft.DefaultWidth;
        RoadDraftJunction? startJunction = null;
        if (hit is { } h)
        {
            if (h.Fraction <= 0) startJunction = h.Road.Start;
            else if (h.Fraction >= 1) startJunction = h.Road.End;
            else startJunction = draft.SplitRoad(h.Road, h.Segment, h.Point, Roads!.ModName).Junction;
        }

        var road = draft.CreateRoad(at, width, Roads!.ModName, startJunction);
        SelectSingle(road);
        _state = RoadState.Drawing;
        player.Notice("Start road");
    }

    /// <summary>
    /// Moves the trailing point of the road being drawn to the pointer (once > 10 from the start).
    /// </summary>
    void UpdateDrawingTail(Vector2 p)
    {
        var road = SelectedRoads[0];
        if (road.Points.Count < 2) return;

        var target = _hover is { } h && h.Road != road ? h.Point : GroundAt(p);
        if (target is not { } pos) return;

        if (road.Points.Count > 2 || Vector3.DistanceSquared(road.Points[0], pos) > StartFollowSq)
            road.Points[^1] = pos;
    }

    /// <summary>
    /// Left click while drawing: joins hovered road (splitting if inner) and ends, else appends a new road marker.
    /// </summary>
    bool ClickWhileDrawing(RoadDraft draft, Vector3? ground)
    {
        if (SelectedRoads.Count == 0)
        {
            _state = RoadState.Idle;
            return false;
        }

        var road = SelectedRoads[0];
        if (_hover is { } hit && hit.Road != road)
        {
            RoadDraftJunction targetJunction = hit.Fraction <= 0 ? hit.Road.Start
                : hit.Fraction >= 1 ? hit.Road.End
                : draft.SplitRoad(hit.Road, hit.Segment, hit.Point, Roads!.ModName).Junction;

            var kept = draft.ConnectEnd(road, targetJunction);
            SelectSingle(kept);
            _state = RoadState.Idle;
            Roads!.Commit();
            return true;
        }

        if (ground is not { } pos) return true;

        road.Points[^1] = pos;
        road.Points.Add(pos);
        RoadDraft.Measure(road);
        player.Notice("Place road marker");
        return true;
    }

    /// <summary>
    /// Right click while drawing: erases the road if fewer than 3 points remain, else drops the trailing preview point, merges its start junction if
    /// eligible, and commits.
    /// </summary>
    void StopDrawing()
    {
        if (Roads?.Draft is not { } draft || SelectedRoads.Count == 0)
        {
            _state = RoadState.Idle;
            return;
        }

        var road = SelectedRoads[0];
        RoadDraftRoad? merged;
        if (road.Points.Count < 3)
        {
            var (startJ, _) = draft.EraseRoad(road);
            merged = draft.TryMergeJunction(startJ);
            SelectSingle(merged);
        }
        else
        {
            road.Points.RemoveAt(road.Points.Count - 1);
            RoadDraft.Measure(road);
            merged = draft.TryMergeJunction(road.Start);
            if (merged is not null) SelectSingle(merged);
        }

        _state = RoadState.Idle;
        Roads.Commit();
        player.Notice("Stop road");
    }

    /// <summary>
    /// Adds every non-locked road whose segment intersects the screen rectangle [<paramref name="a"/>, <paramref name="b"/>] to
    /// <see cref="SelectedRoads"/>.
    /// </summary>
    void SelectRoadsInBox(RoadDraft draft, Vector2 a, Vector2 b)
    {
        float x0 = MathF.Min(a.X, b.X), x1 = MathF.Max(a.X, b.X);
        float y0 = MathF.Min(a.Y, b.Y), y1 = MathF.Max(a.Y, b.Y);
        foreach (var road in draft.Roads)
        {
            if (SelectedRoads.Contains(road) || Roads!.Provenance(road) == LevelObjectState.Locked) continue;

            for (int i = 0; i + 1 < road.Points.Count; i++)
            {
                if (player.Project(road.Points[i]) is not { } pa || player.Project(road.Points[i + 1]) is not { } pb) continue;
                if (!SegmentIntersectsRect(pa, pb, x0, y0, x1, y1)) continue;

                SelectedRoads.Add(road);
                break;
            }
        }
    }

    /// <summary>
    /// Posts the original's green selection message: <c>Select road &lt;fraction&gt;</c>, plus <c> Junction &lt;n&gt;</c> at an end.
    /// </summary>
    void AnnounceSelection(RoadHit hit)
    {
        string suffix = hit.Fraction <= 0 ? $" Junction {hit.Road.Start.Number}"
            : hit.Fraction >= 1 ? $" Junction {hit.Road.End.Number}"
            : "";
        player.Notice(string.Create(CultureInfo.InvariantCulture, $"Select road {hit.Fraction:0.######}{suffix}"));
    }

    #endregion

    #region Hover raycast

    /// <summary>
    /// Raycasts the pointer against every non-locked road's ribbon planes, matching the original's <c>FUN_14045ac00</c> and junction lock check.
    /// </summary>
    void UpdateHover(Vector2 p)
    {
        _hover = null;
        if (Roads?.Draft is not { } draft || player.Ray(p) is not { } ray) return;

        var drawing = _state == RoadState.Drawing && SelectedRoads.Count > 0 ? SelectedRoads[0] : null;
        foreach (var road in draft.Roads)
        {
            if (road == drawing || road.Points.Count < 2) continue;
            if (Roads.Provenance(road) == LevelObjectState.Locked) continue;

            float walked = 0;
            float total = road.Length > 0 ? road.Length : RoadDraft.Measure(road);
            for (int i = 0; i + 1 < road.Points.Count; i++)
            {
                var a = road.Points[i];
                var b = road.Points[i + 1];
                var delta = b - a;
                float segLen = delta.Length();
                if (segLen < 1e-4f) continue;

                if (HitSegmentPlane(ray.Origin, ray.Direction, a, b, delta, segLen, road.Width, out float u, out var point))
                {
                    float frac = total > 0 ? Math.Clamp((walked + u * segLen) / total, 0f, 1f) : 0f;
                    float endSnap = road.Width * 0.5f / segLen;
                    if (i == 0 && u <= endSnap) (frac, point) = (0f, road.Points[0]);
                    else if (i == road.Points.Count - 2 && 1f - u <= endSnap) (frac, point) = (1f, road.Points[^1]);

                    // At an end junction, refuse hover if any connected road is locked by a later mod (except while drawing).
                    if (_state != RoadState.Drawing && (frac <= 0 || frac >= 1))
                    {
                        var junction = frac <= 0 ? road.Start : road.End;
                        if (junction.Roads.Any(r => Roads.Provenance(r) == LevelObjectState.Locked))
                        {
                            walked += segLen;
                            continue;
                        }
                    }

                    _hover = new RoadHit(road, i, frac, point);
                    return;
                }

                walked += segLen;
            }
        }
    }

    /// <summary>
    /// Intersects <paramref name="origin"/> + t * <paramref name="dir"/> with the tilted ribbon plane of segment (<paramref name="a"/>,
    /// <paramref name="b"/>) whose normal is <c>(delta × UnitY) × delta</c>; returns true when the hit lies within half-width laterally and along
    /// the segment.
    /// </summary>
    static bool HitSegmentPlane(Vector3 origin, Vector3 dir, Vector3 a, Vector3 b, Vector3 delta, float segLen, float width,
        out float u, out Vector3 point)
    {
        u = 0;
        point = Vector3.Zero;
        var side = Vector3.Cross(delta, Vector3.UnitY);
        float sideLen = side.Length();
        if (sideLen < 1e-4f) return false;

        side /= sideLen;
        var normal = Vector3.Normalize(Vector3.Cross(side, delta));
        float denom = Vector3.Dot(dir, normal);
        if (MathF.Abs(denom) < 1e-5f) return false;

        float t = Vector3.Dot(a - origin, normal) / denom;
        if (t <= 0) return false;

        var hit = origin + dir * t;
        var rel = hit - a;
        float along = Vector3.Dot(rel, delta) / (segLen * segLen);
        float halfW = width * 0.5f;
        float endPad = halfW / segLen;
        if (along < -endPad || along > 1f + endPad) return false;

        float lateral = MathF.Abs(Vector3.Dot(rel, side));
        if (lateral > halfW) return false;

        u = Math.Clamp(along, 0f, 1f);
        point = Vector3.Lerp(a, b, u);
        return true;
    }

    /// <summary>
    /// Terrain point under screen position <paramref name="p"/>; null when the ray misses.
    /// </summary>
    Vector3? GroundAt(Vector2 p) =>
        player.Ray(p) is { } ray ? player.Picking.GroundHit(ray.Origin, ray.Direction, GroundReach) : null;

    #endregion

    #region Drawing

    /// <summary>
    /// Draws road ribbons, hover circle, box selection rectangle or foliage removal discs over the frame via <see cref="DebugOverlay"/>.
    /// </summary>
    internal void Draw(DebugOverlay o, Vector2 pointer)
    {
        if (!Active || Roads?.Draft is not { } draft) return;

        if (FoliageMode)
        {
            DrawDiscs(o, draft);
            return;
        }

        DrawRoads(o, draft);
        if (_hover is { } hover) DrawCircle(o, hover.Point, hover.Road.Width * 0.5f, HoverCircleColour, fill: false);
        if (_boxSelecting) DrawSelectionBox(o, _pressPixel, pointer);
    }

    /// <summary>
    /// Draws every road within <see cref="DrawRange"/> of the camera as a flat translucent ribbon of its width.
    /// </summary>
    void DrawRoads(DebugOverlay o, RoadDraft draft)
    {
        var eye = player.Eye;
        float rangeSq = DrawRange * DrawRange;
        var selectedSet = SelectedRoads.Count > 0 ? SelectedRoads.ToHashSet() : null;

        foreach (var road in draft.Roads)
        {
            if (road.Points.Count < 2) continue;

            var colour = ColourOf(road, selectedSet?.Contains(road) == true);
            float halfW = road.Width * 0.5f;
            for (int i = 0; i + 1 < road.Points.Count; i++)
            {
                var a = road.Points[i];
                var b = road.Points[i + 1];
                if (Vector3.DistanceSquared(a, eye) > rangeSq && Vector3.DistanceSquared(b, eye) > rangeSq) continue;

                DrawRibbonSegment(o, a, b, halfW, colour);
            }
        }
    }

    /// <summary>
    /// Projects and draws one flat quad ribbon for segment (<paramref name="a"/>, <paramref name="b"/>) of width <c>2 * halfW</c>.
    /// </summary>
    void DrawRibbonSegment(DebugOverlay o, Vector3 a, Vector3 b, float halfW, Vector4 colour)
    {
        var delta = new Vector2(b.X - a.X, b.Z - a.Z);
        float len = delta.Length();
        if (len < 1e-4f) return;

        var perp = new Vector3(-delta.Y / len * halfW, 0, delta.X / len * halfW);
        if (player.Project(a - perp) is not { } aL || player.Project(a + perp) is not { } aR
            || player.Project(b - perp) is not { } bL || player.Project(b + perp) is not { } bR)
            return;

        o.Triangle(aL, bL, bR, colour);
        o.Triangle(aL, bR, aR, colour);
    }

    /// <summary>
    /// Draws every active foliage removal disc within <see cref="DrawRange"/> as a translucent green circle.
    /// </summary>
    void DrawDiscs(DebugOverlay o, RoadDraft draft)
    {
        var eye = player.Eye;
        float rangeSq = DrawRange * DrawRange;
        foreach (var disc in draft.Discs)
        {
            if (disc.Radius <= 0) continue;
            if (Vector3.DistanceSquared(disc.Position, eye) > rangeSq) continue;

            bool selected = disc == SelectedDisc;
            DrawCircle(o, disc.Position, disc.Radius, selected ? DiscSelectedColour : DiscColour, fill: true);
            DrawCircle(o, disc.Position, disc.Radius, selected ? HoverCircleColour : DiscBorderColour, fill: false);
        }
    }

    /// <summary>
    /// Projects and draws a horizontal circle in world space (24 segments) as either a filled fan or an outline.
    /// </summary>
    void DrawCircle(DebugOverlay o, Vector3 centre, float radius, Vector4 colour, bool fill)
    {
        const int segments = 24;
        Vector2? screenCentre = fill ? player.Project(centre) : null;
        if (fill && screenCentre is null) return;

        Vector2? prev = null;
        Vector2? first = null;
        for (int i = 0; i < segments; i++)
        {
            float angle = i * (MathF.Tau / segments);
            var world = new Vector3(centre.X + MathF.Sin(angle) * radius, centre.Y, centre.Z + MathF.Cos(angle) * radius);
            if (player.Project(world) is not { } cur)
            {
                prev = null;
                continue;
            }

            first ??= cur;
            if (prev is { } p)
            {
                if (fill) o.Triangle(screenCentre!.Value, p, cur, colour);
                else o.Line(p.X, p.Y, cur.X, cur.Y, 1.5f, colour);
            }

            prev = cur;
        }

        if (prev is { } last && first is { } start)
        {
            if (fill) o.Triangle(screenCentre!.Value, last, start, colour);
            else o.Line(last.X, last.Y, start.X, start.Y, 1.5f, colour);
        }
    }

    /// <summary>
    /// Draws the screen-space box selection rectangle between <paramref name="a"/> and <paramref name="b"/>.
    /// </summary>
    static void DrawSelectionBox(DebugOverlay o, Vector2 a, Vector2 b)
    {
        float x0 = MathF.Min(a.X, b.X), x1 = MathF.Max(a.X, b.X);
        float y0 = MathF.Min(a.Y, b.Y), y1 = MathF.Max(a.Y, b.Y);
        o.Rect(x0, y0, x1, y1, BoxFillColour);
        o.Line(x0, y0, x1, y0, 1.5f, BoxEdgeColour);
        o.Line(x1, y0, x1, y1, 1.5f, BoxEdgeColour);
        o.Line(x1, y1, x0, y1, 1.5f, BoxEdgeColour);
        o.Line(x0, y1, x0, y0, 1.5f, BoxEdgeColour);
    }

    /// <summary>
    /// Ribbon colour for <paramref name="road"/> by selection, provenance and hidden flag.
    /// </summary>
    Vector4 ColourOf(RoadDraftRoad road, bool selected)
    {
        if (selected) return SelectedColour;

        return (Roads!.Provenance(road), road.Hidden) switch
        {
            (LevelObjectState.Locked, false) => LockedColour,
            (LevelObjectState.Locked, true) => LockedHiddenColour,
            (LevelObjectState.Owned, false) => OwnedColour,
            (LevelObjectState.Owned, true) => OwnedHiddenColour,
            (LevelObjectState.Modified or LevelObjectState.Changed, false) => ModifiedColour,
            (LevelObjectState.Modified or LevelObjectState.Changed, true) => ModifiedHiddenColour,
            (_, false) => DefaultColour,
            (_, true) => DefaultHiddenColour,
        };
    }

    /// <summary>
    /// Converts a 24-bit RGB hex value plus alpha to a <see cref="Vector4"/>.
    /// </summary>
    static Vector4 Rgba(int rgb, float alpha) =>
        new(((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, alpha);

    /// <summary>
    /// Whether 2D segment (<paramref name="a"/>, <paramref name="b"/>) intersects axis-aligned rectangle [<paramref name="x0"/>, <paramref name="x1"/>]
    /// × [<paramref name="y0"/>, <paramref name="y1"/>] (Liang-Barsky clipping).
    /// </summary>
    static bool SegmentIntersectsRect(Vector2 a, Vector2 b, float x0, float y0, float x1, float y1)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float t0 = 0, t1 = 1;
        if (!Clip(-dx, a.X - x0, ref t0, ref t1) || !Clip(dx, x1 - a.X, ref t0, ref t1)
            || !Clip(-dy, a.Y - y0, ref t0, ref t1) || !Clip(dy, y1 - a.Y, ref t0, ref t1))
            return false;

        return t0 <= t1;

        static bool Clip(float p, float q, ref float tMin, ref float tMax)
        {
            if (MathF.Abs(p) < 1e-6f) return q >= 0;

            float r = q / p;
            if (p < 0)
            {
                if (r > tMax) return false;
                if (r > tMin) tMin = r;
            }
            else
            {
                if (r < tMin) return false;
                if (r < tMax) tMax = r;
            }

            return true;
        }
    }

    #endregion
}
