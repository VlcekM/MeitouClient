using System.Numerics;
using Meitou.Game.Rendering.Overlays;

namespace Meitou.Game.Ui;

/// <summary>
/// What a transform gizmo acts on: where it stands, how it moves there and, when it can turn, its yaw (radians, the simulation's: forward is
/// (sin, 0, cos)) and its pitch (radians, positive looks up). A subject with an <see cref="Orientation"/> turns freely instead: a ring about each axis
/// of <see cref="Frame"/>.
/// </summary>
/// <param name="Origin">The point the gizmo is drawn at.</param>
/// <param name="Move">Puts the subject's origin at a world point (the subject keeps its own bounds).</param>
/// <param name="Yaw">The subject's yaw; null: it does not turn about the vertical.</param>
/// <param name="SetYaw">Sets the yaw.</param>
/// <param name="Pitch">The subject's pitch; null: it does not pitch.</param>
/// <param name="SetPitch">Sets the pitch.</param>
sealed record GizmoSubject(Vector3 Origin, Action<Vector3> Move, Func<float>? Yaw = null, Action<float>? SetYaw = null, Func<float>? Pitch = null,
    Action<float>? SetPitch = null)
{
    /// <summary>
    /// The axes the arrows and the turning rings follow: the world's (identity), or a turned frame (the level editor's LOCAL axis).
    /// </summary>
    public Quaternion Frame { get; init; } = Quaternion.Identity;

    /// <summary>
    /// Whether the arrows are shown (the level editor shows them in its POSITION and SCALE modes).
    /// </summary>
    public bool Arrows { get; init; } = true;

    /// <summary>
    /// Whether the arrows draw cube/box end caps (SCALE mode) instead of triangular arrowheads (POSITION mode).
    /// </summary>
    public bool ScaleCaps { get; init; }

    /// <summary>
    /// The subject's orientation; with it (and <see cref="SetOrientation"/>) the gizmo shows a ring about each axis of <see cref="Frame"/>.
    /// </summary>
    public Func<Quaternion>? Orientation { get; init; }

    /// <summary>
    /// Sets the orientation.
    /// </summary>
    public Action<Quaternion>? SetOrientation { get; init; }
}

/// <summary>
/// The handles of a transform gizmo.
/// </summary>
enum GizmoHandle
{
    /// <summary>
    /// None.
    /// </summary>
    None,

    /// <summary>
    /// The arrow along the frame's X axis (red).
    /// </summary>
    X,

    /// <summary>
    /// The arrow along the frame's Y axis, up (green).
    /// </summary>
    Y,

    /// <summary>
    /// The arrow along the frame's Z axis (blue).
    /// </summary>
    Z,

    /// <summary>
    /// The ring that turns the subject about the vertical (yellow).
    /// </summary>
    Yaw,

    /// <summary>
    /// The ring that pitches the subject up and down (magenta).
    /// </summary>
    Pitch,

    /// <summary>
    /// The ring that turns an oriented subject about the frame's X axis (red).
    /// </summary>
    TurnX,

    /// <summary>
    /// The ring that turns an oriented subject about the frame's Y axis (green).
    /// </summary>
    TurnY,

    /// <summary>
    /// The ring that turns an oriented subject about the frame's Z axis (blue).
    /// </summary>
    TurnZ,
}

/// <summary>
/// A transform gizmo (photo mode's, docs/viewer.md "Photo mode", and the level editor's, docs/game/level-editor.md): three arrows (a drag moves
/// along that axis only), and where the subject turns a ring for its yaw and, for a spot, one for its pitch, or for an oriented subject a ring about
/// each axis. Drawn over the picture at a constant size on screen, never in a saved picture; the handle under the pointer is lit, and a press
/// within a few pixels of one takes it before what lies under it. The subject keeps its own bounds.
/// </summary>
sealed class TransformGizmo
{
    #region State

    /// <summary>
    /// The arrows' length and the rings' radius on screen, in pixels at 1080 p.
    /// </summary>
    const float ArrowPixels = 90, RingPixels = 60;

    /// <summary>
    /// Where an arrow starts along its length (pixels at 1080 p): the middle is left to the light's icon, half a side (15 px) and a little more.
    /// </summary>
    const float ArrowStart = 18;

    /// <summary>
    /// How near the pointer must come to a handle to take it, in pixels at 1080 p.
    /// </summary>
    const float HitPixels = 9;

    /// <summary>
    /// The strokes of a ring.
    /// </summary>
    const int RingSteps = 48;

    /// <summary>
    /// The ring handles, in the order of <see cref="_rings"/>.
    /// </summary>
    static readonly GizmoHandle[] RingHandles = [GizmoHandle.Yaw, GizmoHandle.Pitch, GizmoHandle.TurnX, GizmoHandle.TurnY, GizmoHandle.TurnZ];

    /// <summary>
    /// The handle under the pointer.
    /// </summary>
    public GizmoHandle Hover { get; private set; }

    /// <summary>
    /// The handle being dragged.
    /// </summary>
    public GizmoHandle Active { get; private set; }

    /// <summary>
    /// A handle is being dragged.
    /// </summary>
    public bool Dragging => Active != GizmoHandle.None;

    /// <summary>
    /// The subject of the last <see cref="Layout"/>, and where it stood.
    /// </summary>
    GizmoSubject? _subject;

    /// <summary>
    /// The world length of a pixel at the subject (at 1080 p), the origin on screen.
    /// </summary>
    float _pixel;

    /// <summary>
    /// The origin on screen, and the axis arrows' ends.
    /// </summary>
    Vector2 _origin;

    /// <summary>
    /// The arrows' ends on screen, by X, Y, Z (the origin's when the arrows are not shown).
    /// </summary>
    readonly Vector2[] _tips = new Vector2[3];

    /// <summary>
    /// The rings on screen, by <see cref="RingHandles"/> (empty when the subject has none).
    /// </summary>
    readonly List<Vector2>[] _rings = [[], [], [], [], []];

    /// <summary>
    /// What a drag began with: the origin, the frame and the orientation.
    /// </summary>
    Vector3 _startOrigin;

    /// <summary>
    /// The frame and the orientation when the drag began.
    /// </summary>
    Quaternion _startFrame = Quaternion.Identity, _startOrientation = Quaternion.Identity;

    /// <summary>
    /// The starting parameter of the drag (along the axis, or the ring angle) and the subject's angle then.
    /// </summary>
    float _startParameter, _startAngle;

    #endregion

    #region Layout

    /// <summary>
    /// The pixel scale of a frame (1 at 1080 p, at least 0.75).
    /// </summary>
    static float Unit(PlayerInterface view) => Math.Max(0.75f, view.Height / 1080f);

    /// <summary>
    /// The world length one pixel spans at <paramref name="at"/>, from the angle between the rays through two pixels of the centre, 64 apart.
    /// The angle is the length of the directions' cross product: the arc cosine of their dot product, a hair under 1 for neighbouring pixels, took
    /// a handful of values in single precision, and the gizmo changed size in steps as the camera moved.
    /// </summary>
    static float PixelAt(PlayerInterface view, Vector3 at)
    {
        const float apart = 64;
        var centre = new Vector2(view.Width / 2f, view.Height / 2f);
        if (view.Ray(centre - Vector2.UnitX * (apart / 2)) is not { } a || view.Ray(centre + Vector2.UnitX * (apart / 2)) is not { } b) return 0.1f;

        float angle = MathF.Asin(Math.Clamp(Vector3.Cross(a.Direction, b.Direction).Length(), 0, 1)) / apart;
        return Math.Max(angle * Vector3.Distance(view.Eye, at), 1e-4f);
    }

    /// <summary>
    /// Axis <paramref name="k"/> (0 X, 1 Y, 2 Z) of <paramref name="frame"/>.
    /// </summary>
    static Vector3 FrameAxis(Quaternion frame, int k) => Vector3.Transform(k == 0 ? Vector3.UnitX : k == 1 ? Vector3.UnitY : Vector3.UnitZ, frame);

    /// <summary>
    /// The axis index of an arrow or a turning ring (0 X, 1 Y, 2 Z).
    /// </summary>
    static int AxisIndex(GizmoHandle handle) => handle switch
    {
        GizmoHandle.X or GizmoHandle.TurnX => 0,
        GizmoHandle.Y or GizmoHandle.TurnY => 1,
        _ => 2,
    };

    /// <summary>
    /// Whether <paramref name="handle"/> is an arrow.
    /// </summary>
    static bool IsArrow(GizmoHandle handle) => handle is GizmoHandle.X or GizmoHandle.Y or GizmoHandle.Z;

    /// <summary>
    /// Whether <paramref name="handle"/> is a ring about an axis of the frame.
    /// </summary>
    static bool IsTurn(GizmoHandle handle) => handle is GizmoHandle.TurnX or GizmoHandle.TurnY or GizmoHandle.TurnZ;

    /// <summary>
    /// Lays the gizmo of <paramref name="subject"/> out for this frame (null: none), and finds the handle under <paramref name="pointer"/> unless one
    /// is being dragged. False when there is nothing to show (no subject, or its origin is behind the camera).
    /// </summary>
    public bool Layout(PlayerInterface view, GizmoSubject? subject, Vector2 pointer)
    {
        _subject = null;
        Hover = GizmoHandle.None;
        if (subject is null || view.Project(subject.Origin) is not { } origin) return false;

        float u = Unit(view);
        _subject = subject;
        _origin = origin;
        _pixel = PixelAt(view, subject.Origin) * u;
        for (int k = 0; k < 3; k++)
            _tips[k] = subject.Arrows ? view.Project(subject.Origin + FrameAxis(subject.Frame, k) * ArrowPixels * _pixel) ?? origin : origin;

        LayRings(view, subject);
        if (!Dragging) Hover = Nearest(pointer, u);
        return true;
    }

    /// <summary>
    /// The subject's rings on screen: its yaw and pitch, or one about each axis of its frame when it has an orientation.
    /// </summary>
    void LayRings(PlayerInterface view, GizmoSubject subject)
    {
        foreach (var ring in _rings) ring.Clear();
        if (subject.Yaw is not null) Ring(view, subject.Origin, Vector3.UnitX, Vector3.UnitZ, _rings[0]);
        if (subject.Pitch is not null)
        {
            float yaw = subject.Yaw?.Invoke() ?? 0;
            Ring(view, subject.Origin, new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw)), Vector3.UnitY, _rings[1]);
        }

        if (subject.Orientation is null || subject.SetOrientation is null) return;

        for (int k = 0; k < 3; k++)
            Ring(view, subject.Origin, FrameAxis(subject.Frame, (k + 1) % 3), FrameAxis(subject.Frame, (k + 2) % 3), _rings[2 + k]);
    }

    /// <summary>
    /// The points of a ring round <paramref name="centre"/> in the plane of <paramref name="a"/> and <paramref name="b"/>, on screen; a point behind
    /// the camera breaks it (left as the origin's).
    /// </summary>
    void Ring(PlayerInterface view, Vector3 centre, Vector3 a, Vector3 b, List<Vector2> into)
    {
        for (int k = 0; k <= RingSteps; k++)
        {
            float t = k * MathF.Tau / RingSteps;
            var world = centre + (a * MathF.Cos(t) + b * MathF.Sin(t)) * RingPixels * _pixel;
            into.Add(view.Project(world) ?? _origin);
        }
    }

    /// <summary>
    /// The handle nearest <paramref name="pointer"/> within <see cref="HitPixels"/>.
    /// </summary>
    GizmoHandle Nearest(Vector2 pointer, float u)
    {
        float best = HitPixels * u;
        var found = GizmoHandle.None;
        for (int k = 0; k < 3; k++)
        {
            var toward = _tips[k] - _origin;
            if (toward.Length() < 4) continue;

            var from = _origin + Vector2.Normalize(toward) * Math.Min(ArrowStart * u, toward.Length() * 0.4f);
            float d = DistanceToSegment(pointer, from, _tips[k]);
            if (d < best) (best, found) = (d, GizmoHandle.X + k);
        }

        for (int r = 0; r < _rings.Length; r++)
        {
            float d = DistanceToPolyline(pointer, _rings[r]);
            if (d < best) (best, found) = (d, RingHandles[r]);
        }

        return found;
    }

    /// <summary>
    /// The distance from <paramref name="p"/> to the segment <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float length = ab.LengthSquared();
        float t = length < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / length, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>
    /// The distance from <paramref name="p"/> to the polyline <paramref name="line"/> (infinite when it is empty).
    /// </summary>
    static float DistanceToPolyline(Vector2 p, List<Vector2> line)
    {
        float best = float.PositiveInfinity;
        for (int i = 1; i < line.Count; i++) best = MathF.Min(best, DistanceToSegment(p, line[i - 1], line[i]));
        return best;
    }

    /// <summary>
    /// A point on the handle on screen, for a drag that does not come from the mouse (the control channel): the middle of an arrow, a point of a ring.
    /// </summary>
    public Vector2? Anchor(GizmoHandle handle)
    {
        if (_subject is null) return null;
        if (IsArrow(handle)) return _subject.Arrows ? (_origin + _tips[handle - GizmoHandle.X]) / 2 : null;

        int r = Array.IndexOf(RingHandles, handle);
        return r >= 0 && _rings[r].Count > 0 ? _rings[r][RingSteps / 8] : null;
    }

    #endregion

    #region Dragging

    /// <summary>
    /// A press at <paramref name="pixel"/>: takes the handle there and starts dragging it (the layout of <paramref name="subject"/> is made afresh);
    /// false when no handle is there.
    /// </summary>
    public bool Press(PlayerInterface view, GizmoSubject? subject, Vector2 pixel)
    {
        if (!Layout(view, subject, pixel) || Hover == GizmoHandle.None || view.Ray(pixel) is not { } ray) return false;

        var handle = Hover;
        (_startOrigin, _startFrame) = (subject!.Origin, subject.Frame);
        _startOrientation = subject.Orientation?.Invoke() ?? Quaternion.Identity;
        var parameter = Parameter(handle, ray, subject);
        if (parameter is null) return false;

        (Active, _startParameter) = (handle, parameter.Value);
        _startAngle = handle == GizmoHandle.Yaw ? subject.Yaw!() : handle == GizmoHandle.Pitch ? subject.Pitch!() : 0;
        return true;
    }

    /// <summary>
    /// The pointer moved while dragging: the subject follows along the handle (an arrow: its axis only; a ring: the angle round it).
    /// </summary>
    public void Drag(PlayerInterface view, Vector2 pixel)
    {
        if (!Dragging || _subject is not { } subject || view.Ray(pixel) is not { } ray) return;
        if (Parameter(Active, ray, subject) is not { } now) return;

        float delta = now - _startParameter;
        if (IsArrow(Active)) subject.Move(_startOrigin + FrameAxis(_startFrame, AxisIndex(Active)) * delta);
        else if (IsTurn(Active)) Turn(subject, Wrap(delta));
        else if (Active == GizmoHandle.Yaw) subject.SetYaw!(_startAngle + Wrap(delta));
        else subject.SetPitch!(_startAngle + Wrap(delta));
    }

    /// <summary>
    /// Turns an oriented subject by <paramref name="angle"/> about the dragged ring's axis (the frame's when the drag began), after the orientation
    /// it had then.
    /// </summary>
    void Turn(GizmoSubject subject, float angle)
    {
        var axis = FrameAxis(_startFrame, AxisIndex(Active));
        subject.SetOrientation!(Quaternion.Normalize(Quaternion.Concatenate(_startOrientation, Quaternion.CreateFromAxisAngle(axis, angle))));
    }

    /// <summary>
    /// The drag ended.
    /// </summary>
    public void Release() => Active = GizmoHandle.None;

    /// <summary>
    /// Where the pointer's ray meets <paramref name="handle"/> of the drag's start: for an arrow the distance along its axis from the start origin of
    /// the point of the axis nearest the ray, for a ring the angle (radians) of where the ray meets its plane; null when the ray runs along it.
    /// </summary>
    float? Parameter(GizmoHandle handle, (Vector3 Origin, Vector3 Direction) ray, GizmoSubject subject)
    {
        if (IsArrow(handle)) return AlongAxis(FrameAxis(_startFrame, AxisIndex(handle)), ray, _startOrigin);
        if (IsTurn(handle))
        {
            int k = AxisIndex(handle);
            return RingAngle(ray, _startOrigin, FrameAxis(_startFrame, k), FrameAxis(_startFrame, (k + 1) % 3), FrameAxis(_startFrame, (k + 2) % 3));
        }

        float heading = subject.Yaw?.Invoke() ?? 0;
        var forward = new Vector3(MathF.Sin(heading), 0, MathF.Cos(heading));
        return handle == GizmoHandle.Yaw
            ? RingAngle(ray, _startOrigin, Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX)
            : RingAngle(ray, _startOrigin, Vector3.Cross(forward, Vector3.UnitY), forward, Vector3.UnitY);
    }

    /// <summary>
    /// The distance along <paramref name="axis"/> from <paramref name="origin"/> of the point of the axis nearest the ray; null when the ray runs
    /// along it.
    /// </summary>
    static float? AlongAxis(Vector3 axis, (Vector3 Origin, Vector3 Direction) ray, Vector3 origin)
    {
        var w = origin - ray.Origin;
        float b = Vector3.Dot(axis, ray.Direction), d = Vector3.Dot(axis, w), e = Vector3.Dot(ray.Direction, w);
        float denominator = 1 - b * b;
        return denominator < 1e-4f ? null : (b * e - d) / denominator;
    }

    /// <summary>
    /// The angle (radians, from <paramref name="a"/> toward <paramref name="b"/>) of where the ray meets the plane through <paramref name="origin"/>
    /// with <paramref name="normal"/>; null when the ray runs along the plane or meets it behind the eye.
    /// </summary>
    static float? RingAngle((Vector3 Origin, Vector3 Direction) ray, Vector3 origin, Vector3 normal, Vector3 a, Vector3 b)
    {
        float along = Vector3.Dot(ray.Direction, normal);
        if (MathF.Abs(along) < 1e-3f) return null;

        float t = Vector3.Dot(origin - ray.Origin, normal) / along;
        if (t <= 0) return null;

        var local = ray.Origin + ray.Direction * t - origin;
        return MathF.Atan2(Vector3.Dot(local, b), Vector3.Dot(local, a));
    }

    /// <summary>
    /// An angle brought to -pi..pi.
    /// </summary>
    static float Wrap(float angle)
    {
        while (angle > MathF.PI) angle -= MathF.Tau;
        while (angle < -MathF.PI) angle += MathF.Tau;
        return angle;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// The handle's colour.
    /// </summary>
    static Vector3 ColourOf(GizmoHandle handle) => handle switch
    {
        GizmoHandle.X or GizmoHandle.TurnX => new Vector3(1, 0.25f, 0.25f),
        GizmoHandle.Y or GizmoHandle.TurnY => new Vector3(0.35f, 1, 0.35f),
        GizmoHandle.Z or GizmoHandle.TurnZ => new Vector3(0.35f, 0.55f, 1),
        GizmoHandle.Yaw => new Vector3(1, 0.85f, 0.3f),
        _ => new Vector3(1, 0.4f, 0.9f),
    };

    /// <summary>
    /// Draws the gizmo of <paramref name="subject"/> over the picture (nothing when it has none): the rings, then the arrows with their heads (or
    /// scale box caps in <see cref="GizmoSubject.ScaleCaps"/> mode); the handle under the pointer, or being dragged, is lit and thicker.
    /// </summary>
    public void Draw(DebugOverlay o, PlayerInterface view, GizmoSubject? subject, Vector2 pointer)
    {
        if (!Layout(view, subject, pointer)) return;

        float u = Unit(view);
        for (int r = 0; r < _rings.Length; r++) DrawRing(o, RingHandles[r], _rings[r], u);
        for (int k = 0; k < 3; k++) Arrow(o, GizmoHandle.X + k, u, _tips[k]);
        if (_subject!.ScaleCaps) DrawScaleOrigin(o, u);
    }

    /// <summary>
    /// Small centre square drawn in <see cref="GizmoSubject.ScaleCaps"/> mode to distinguish the scale gizmo from the position gizmo at a glance.
    /// </summary>
    void DrawScaleOrigin(DebugOverlay o, float u)
    {
        float half = 4.5f * u;
        DrawQuad(o, _origin, Vector2.UnitX, Vector2.UnitY, half + u, new Vector4(0, 0, 0, 0.55f));
        DrawQuad(o, _origin, Vector2.UnitX, Vector2.UnitY, half, new Vector4(0.95f, 0.92f, 0.84f, 0.9f));
    }

    /// <summary>
    /// One ring, lit and thicker under the pointer or while dragged.
    /// </summary>
    void DrawRing(DebugOverlay o, GizmoHandle handle, List<Vector2> ring, float u)
    {
        bool lit = handle == (Dragging ? Active : Hover);
        var colour = new Vector4(ColourOf(handle), lit ? 1 : 0.7f);
        float thickness = (lit ? 3.5f : 2f) * u;
        for (int i = 1; i < ring.Count; i++) o.Line(ring[i - 1].X, ring[i - 1].Y, ring[i].X, ring[i].Y, thickness, colour);
    }

    /// <summary>
    /// One arrow: a stroke from near the origin to its tip, capped with a triangular head (POSITION) or a filled box cap (SCALE).
    /// </summary>
    void Arrow(DebugOverlay o, GizmoHandle handle, float u, Vector2 tip)
    {
        var toward = tip - _origin;
        if (toward.Length() < 4) return;

        bool lit = handle == (Dragging ? Active : Hover);
        var colour = new Vector4(ColourOf(handle), lit ? 1 : 0.8f);
        var dark = new Vector4(0, 0, 0, 0.5f);
        var way = Vector2.Normalize(toward);
        var side = new Vector2(-way.Y, way.X);
        var from = _origin + way * Math.Min(ArrowStart * u, toward.Length() * 0.4f);
        if (_subject!.ScaleCaps)
        {
            float boxHalf = (lit ? 6.5f : 5.2f) * u;
            var center = tip - way * boxHalf;
            var neck = center - way * boxHalf;
            o.Line(from.X, from.Y, neck.X, neck.Y, (lit ? 6 : 4.5f) * u, dark);
            o.Line(from.X, from.Y, neck.X, neck.Y, (lit ? 3.5f : 2.5f) * u, colour);
            DrawQuad(o, center, way, side, boxHalf + u, dark);
            DrawQuad(o, center, way, side, boxHalf, colour);
            return;
        }

        float head = (lit ? 15 : 12) * u, half = (lit ? 6.5f : 5) * u;
        var arrowNeck = tip - way * head;
        o.Line(from.X, from.Y, arrowNeck.X, arrowNeck.Y, (lit ? 6 : 4.5f) * u, dark);
        o.Line(from.X, from.Y, arrowNeck.X, arrowNeck.Y, (lit ? 3.5f : 2.5f) * u, colour);
        o.Triangle(tip + way * u, arrowNeck + side * (half + u), arrowNeck - side * (half + u), dark);
        o.Triangle(tip, arrowNeck + side * half, arrowNeck - side * half, colour);
    }

    /// <summary>
    /// Draws a filled square centred at <paramref name="center"/> aligned to orthonormal screen axes <paramref name="u"/> and <paramref name="v"/>.
    /// </summary>
    static void DrawQuad(DebugOverlay o, Vector2 center, Vector2 u, Vector2 v, float half, Vector4 colour)
    {
        var a = center - u * half - v * half;
        var b = center + u * half - v * half;
        var c = center + u * half + v * half;
        var d = center - u * half + v * half;
        o.Triangle(a, b, c, colour);
        o.Triangle(a, c, d, colour);
    }

    #endregion
}
