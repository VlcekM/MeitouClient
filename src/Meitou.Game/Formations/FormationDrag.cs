using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Game.Formations;

/// <summary>
/// What a frame of a right drag asks for (<see cref="FormationDrag.Update"/>).
/// </summary>
public enum FormationStepKind
{
    /// <summary>
    /// Nothing: no drag, or one not yet past the threshold.
    /// </summary>
    None,
    /// <summary>
    /// Show where each character will stand (<see cref="FormationStep.Places"/>).
    /// </summary>
    Preview,
    /// <summary>
    /// A plain right click: the game's move of the selection to <see cref="FormationStep.Target"/>.
    /// </summary>
    Move,
    /// <summary>
    /// The drag ended: each character walks to its place.
    /// </summary>
    Formation,
}

/// <summary>
/// One frame's answer of <see cref="FormationDrag.Update"/>: what to do, the press point (a move's target, a formation's centre), each character's
/// place, whether Shift queued the order, the unit direction (X, Z) the formation's front faces, away from the ranks behind it (zero for a
/// plain move), the body radius standing at each place (<see cref="Places"/>' order; empty for a plain move) and the way each place faces (a
/// circle's face out; null: all <see cref="Facing"/>).
/// </summary>
public sealed record FormationStep(FormationStepKind Kind, Vector3 Target, IReadOnlyList<(CharacterId Who, Vector3 Place)> Places, bool Queued,
    Vector2 Facing = default, IReadOnlyList<float>? Radii = null, IReadOnlyList<Vector2>? Facings = null)
{
    /// <summary>
    /// The way place <paramref name="i"/> faces: its own, else the formation's.
    /// </summary>
    public Vector2 FacingAt(int i) => Facings is { } facings && i < facings.Count ? facings[i] : Facing;

    /// <summary>
    /// The body radius at place <paramref name="i"/>: a person's when the step has none.
    /// </summary>
    public float RadiusAt(int i) => Radii is { } radii && i < radii.Count ? radii[i] : FormationLayout.HumanRadius;

    /// <summary>
    /// Nothing this frame.
    /// </summary>
    public static FormationStep None { get; } = new(FormationStepKind.None, default, [], false);
}

/// <summary>
/// A right press on the ground with a group selected, followed to its release (docs/game/formations.md "Dragging"): released within
/// <see cref="DragPixels"/> of the press it is the game's plain move; dragged further, the line from the press to the pointer is the formation's
/// front (laid out in the squad's <see cref="FormationShape"/>: <see cref="FormationShapes"/>), previewed while held and ordered on the release. It faces by the drag's way across the screen
/// (<see cref="Facing"/>), the ranks behind it. Host thread; the inputs are given, so it is pure.
/// </summary>
public sealed class FormationDrag
{
    /// <summary>
    /// How far (screen pixels) the pointer moves from the press before a click becomes a drag.
    /// </summary>
    public const float DragPixels = 12;
    /// <summary>
    /// The fewest selected characters a drag lays out; with fewer the press stays the game's.
    /// </summary>
    public const int MinCharacters = 2;

    /// <summary>
    /// Whether a press is being followed.
    /// </summary>
    bool _pressed;
    /// <summary>
    /// The press's pixel.
    /// </summary>
    Vector2 _pressPixel;
    /// <summary>
    /// The ground under the press, once read.
    /// </summary>
    Vector3? _from;
    /// <summary>
    /// The ground under the pointer last seen, the line's end.
    /// </summary>
    Vector3? _to;
    /// <summary>
    /// Whether Shift was held at the press.
    /// </summary>
    bool _queued;
    /// <summary>
    /// Whether the pointer has gone past <see cref="DragPixels"/>.
    /// </summary>
    bool _dragging;
    /// <summary>
    /// The characters selected at the press.
    /// </summary>
    CharacterId[] _who = [];
    /// <summary>
    /// The pointer's pixel last seen, the drag's end on the screen.
    /// </summary>
    Vector2 _pointer;
    /// <summary>
    /// A world point's screen pixel (null behind the camera), or null when not given: the facing then turns away from the squad.
    /// </summary>
    Func<Vector3, Vector2?>? _project;
    /// <summary>
    /// A character's body radius (<see cref="Simulation.Combat.CombatSteering.Radius"/>), or null when not given: everyone takes a person's room.
    /// </summary>
    Func<CharacterId, float>? _radiusOf;
    /// <summary>
    /// The squads the press lays out, each its shape and how many of <see cref="_who"/> (in order) are its.
    /// </summary>
    (FormationShape Shape, int Count)[] _squads = [];

    /// <summary>
    /// Whether a press is being followed.
    /// </summary>
    public bool Active => _pressed;

    /// <summary>
    /// A right press on the ground at <paramref name="pixel"/>: true when the drag takes it (at least <see cref="MinCharacters"/> selected); a
    /// drag lays out <paramref name="shape"/>.
    /// </summary>
    public bool Press(Vector2 pixel, bool queued, IReadOnlyList<CharacterId> selected, FormationShape shape = FormationShape.Line) =>
        PressSquads(pixel, queued, [(selected, shape)]);

    /// <summary>
    /// A right press with the selection in <paramref name="squads"/>, each laid out in its own shape side by side along the drag
    /// (<see cref="FormationShapes.ArrangeSquads"/>): true when the drag takes it (at least <see cref="MinCharacters"/> in all).
    /// </summary>
    public bool PressSquads(Vector2 pixel, bool queued, IReadOnlyList<(IReadOnlyList<CharacterId> Who, FormationShape Shape)> squads)
    {
        var groups = squads.Where(q => q.Who.Count > 0).ToArray();
        if (groups.Sum(q => q.Who.Count) < MinCharacters) return false;

        (_pressed, _pressPixel, _from, _to, _queued, _dragging) = (true, pixel, null, null, queued, false);
        _who = [.. groups.SelectMany(q => q.Who)];
        _squads = [.. groups.Select(q => (q.Shape, q.Who.Count))];
        return true;
    }

    /// <summary>
    /// A frame: <paramref name="held"/> whether the right button is still down, <paramref name="pointer"/> its pixel, <paramref name="ground"/>
    /// the ground point under a pixel, <paramref name="positionOf"/> where a character stands now (null: not shown) and <paramref name="project"/>
    /// a world point's screen pixel, which sets the facing from the drag's way across the screen (<see cref="Facing"/>); <paramref name="radiusOf"/>
    /// is a character's body radius, the room it takes in the line.
    /// </summary>
    public FormationStep Update(bool held, Vector2 pointer, Func<Vector2, Vector3?> ground, Func<CharacterId, Vector3?> positionOf,
        Func<Vector3, Vector2?>? project = null, Func<CharacterId, float>? radiusOf = null)
    {
        if (!_pressed) return FormationStep.None;

        (_pointer, _project, _radiusOf) = (pointer, project, radiusOf);

        _from ??= ground(_pressPixel);
        if (_from is not { } from)
        {
            if (!held) _pressed = false;
            return FormationStep.None;
        }

        _dragging |= Vector2.Distance(pointer, _pressPixel) >= DragPixels;
        if (_dragging) _to = ground(pointer) ?? _to;
        if (held) return _dragging && _to is { } end ? Lay(FormationStepKind.Preview, from, end, positionOf) : FormationStep.None;

        _pressed = false;
        return _dragging && _to is { } last
            ? Lay(FormationStepKind.Formation, from, last, positionOf)
            : new FormationStep(FormationStepKind.Move, from, [], _queued);
    }

    /// <summary>
    /// Forgets the press (a new world, the mod's frame stopping).
    /// </summary>
    public void Cancel() => _pressed = false;

    /// <summary>
    /// The places of the drag from <paramref name="from"/> to <paramref name="to"/> in the press's shape: each character's ground place, its height
    /// between the ends' (nearest point of the line).
    /// </summary>
    FormationStep Lay(FormationStepKind kind, Vector3 from, Vector3 to, Func<CharacterId, Vector3?> positionOf)
    {
        var standing = _who.Select(id => positionOf(id) ?? from).ToArray();
        var flat = standing.Select(Flat).ToArray();
        var centre = (Flat(from) + Flat(to)) / 2;
        var squad = flat.Aggregate(Vector2.Zero, (sum, p) => sum + p) / flat.Length;
        var rear = Facing((from + to) / 2, Flat(to) - Flat(from)) is { } facing ? centre - facing : squad;
        var radii = _who.Select(id => _radiusOf?.Invoke(id) ?? FormationLayout.HumanRadius).ToArray();
        var squads = new List<(FormationShape, Vector2[], float[])>(_squads.Length);
        int first = 0;
        foreach (var (shape, count) in _squads)
        {
            squads.Add((shape, flat[first..(first + count)], radii[first..(first + count)]));
            first += count;
        }
        var layout = FormationShapes.ArrangeSquads(squads, Flat(from), Flat(to), rear);

        var places = new (CharacterId, Vector3)[_who.Length];
        for (int i = 0; i < _who.Length; i++) places[i] = (_who[i], Lift(layout.Places[i], from, to));

        return new FormationStep(kind, (from + to) / 2, places, _queued, layout.Front, layout.Radii, layout.Facings);
    }

    /// <summary>
    /// The way the formation faces, from the drag's way across the screen (docs/game/formations.md "Facing"): dragged left to right it faces away from
    /// the camera, right to left toward it; in general the drag's screen direction turned a quarter counterclockwise, so the line's normal whose
    /// screen image points that way. Null without a projection, a drag with no length, or a centre behind the camera.
    /// </summary>
    Vector2? Facing(Vector3 centre, Vector2 along)
    {
        var drag = _pointer - _pressPixel;
        if (_project is null || along.LengthSquared() < 1e-6f || drag.LengthSquared() < 1e-6f) return null;

        var normal = Vector2.Normalize(new Vector2(-along.Y, along.X));
        if (_project(centre) is not { } at || _project(centre + new Vector3(normal.X, 0, normal.Y)) is not { } ahead) return null;

        var wanted = new Vector2(drag.Y, -drag.X);   // screen y grows downward: (1, 0) turns to (0, -1), up the screen
        return Vector2.Dot(ahead - at, wanted) >= 0 ? normal : -normal;
    }

    /// <summary>
    /// A ground point's place on the plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>
    /// A plane place at the height of the line from <paramref name="from"/> to <paramref name="to"/> where it is nearest (the order's height is
    /// taken from the ground; this is the preview's).
    /// </summary>
    static Vector3 Lift(Vector2 place, Vector3 from, Vector3 to)
    {
        var axis = Flat(to) - Flat(from);
        float share = axis.LengthSquared() > 1e-6f ? Math.Clamp(Vector2.Dot(place - Flat(from), axis) / axis.LengthSquared(), 0, 1) : 0;
        return new Vector3(place.X, from.Y + (to.Y - from.Y) * share, place.Y);
    }
}
