using System.Numerics;
using Meitou.Modding;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Game.Formations;

/// <summary>
/// The markers in the world that show where each character will stand and the way it will face (docs/game/formations.md "Preview"): at each place the
/// green standing figure Build mode shows at a building's usage nodes (<see cref="FigureMesh"/>), turned toward the formation's front, drawn while
/// the drag is held and shrunk away over <see cref="FadeSeconds"/> once it is ordered. The frame callback sets the places and draws them each
/// frame (<see cref="ModMeshHost"/>, the code mods' own when there are mods: a key not drawn in a frame is gone). Host thread.
/// </summary>
public sealed class FormationMarkers
{
    /// <summary>
    /// The usage node's standing figure (base data BUILDING_PART <c>nodemarker</c>), its feet at the origin and drawn unscaled, as Build mode
    /// draws it. A character at a usage node faces the node's yaw - 90°, so the figure faces its own -X.
    /// </summary>
    public const string FigureMesh = "nodemarker.mesh";
    /// <summary>
    /// The figures' colour: the green of Build mode's placeable ghost.
    /// </summary>
    public static readonly Vector3 Tint = new(0.35f, 1f, 0.45f);
    /// <summary>
    /// How long the figures take to shrink away after the order (real seconds).
    /// </summary>
    public const double FadeSeconds = 1;
    /// <summary>
    /// The key the figures are drawn under.
    /// </summary>
    const string Key = "meitou/formation-markers";

    /// <summary>
    /// The places on the ground, front rank first (empty: nothing shown).
    /// </summary>
    Vector3[] _places = [];
    /// <summary>
    /// Each place's figure size against a person's (its body radius over <see cref="FormationLayout.HumanRadius"/>).
    /// </summary>
    float[] _scales = [];
    /// <summary>
    /// The unit direction (X, Z) each place faces.
    /// </summary>
    Vector2[] _facings = [];
    /// <summary>
    /// The markers' size, 1 while held, falling to 0 after the order.
    /// </summary>
    float _strength;
    /// <summary>
    /// Whether the markers are shrinking (the drag ended).
    /// </summary>
    bool _fading;

    /// <summary>
    /// Whether anything is shown.
    /// </summary>
    public bool Shown => _places.Length > 0;

    /// <summary>
    /// Shows a marker at each of <paramref name="places"/> (on the ground) facing <paramref name="facing"/>, at full size (the drag is held), each
    /// sized to the body radius at its place (<paramref name="radii"/>; a person's when not given) and turned its own way when
    /// <paramref name="facings"/> gives one (a circle's face out).
    /// </summary>
    public void Show(IReadOnlyList<Vector3> places, Vector2 facing, IReadOnlyList<float>? radii = null, IReadOnlyList<Vector2>? facings = null)
    {
        (_places, _strength, _fading) = ([.. places], 1, false);
        _facings = [.. places.Select((_, i) => facings is { } f && i < f.Count ? f[i] : facing)];
        _scales = [.. places.Select((_, i) => ScaleOf(radii, i))];
    }

    /// <summary>
    /// Starts the shrink (the formation was ordered).
    /// </summary>
    public void Fade() => _fading = true;

    /// <summary>
    /// Hides the markers at once (a plain click, a cancelled drag).
    /// </summary>
    public void Clear() => (_places, _scales, _facings, _strength) = ([], [], [], 0);

    /// <summary>
    /// A frame of <paramref name="seconds"/>: shrinks the markers while fading.
    /// </summary>
    public void Advance(double seconds)
    {
        if (!_fading) return;

        _strength = MathF.Max(0, _strength - (float)(seconds / FadeSeconds));
        if (_strength <= 0) Clear();
    }

    /// <summary>
    /// Draws this frame's markers (nothing drawn: they are gone).
    /// </summary>
    internal void Draw(ModMeshHost meshes)
    {
        if (!Shown) return;
        meshes.Draw(Key, Meshes(_places, _facings, _strength, _scales), Tint);
    }

    /// <summary>
    /// The figure of every place in <paramref name="places"/>, facing <paramref name="facing"/>, at <paramref name="size"/> of full, each also
    /// scaled by its entry of <paramref name="scales"/> (1 when not given): a beast's figure as wide as its body.
    /// </summary>
    public static IReadOnlyList<ModMesh> Meshes(IReadOnlyList<Vector3> places, Vector2 facing, float size, IReadOnlyList<float>? scales = null) =>
        Meshes(places, [.. places.Select(_ => facing)], size, scales);

    /// <summary>
    /// <see cref="Meshes(IReadOnlyList{Vector3}, Vector2, float, IReadOnlyList{float}?)"/> with each place facing its entry of
    /// <paramref name="facings"/>.
    /// </summary>
    public static IReadOnlyList<ModMesh> Meshes(IReadOnlyList<Vector3> places, IReadOnlyList<Vector2> facings, float size,
        IReadOnlyList<float>? scales = null) =>
        [.. places.Select((p, i) => new ModMesh(FigureMesh, Figure(size * Scale(scales, i), Turn(facings[i]), p)))];

    /// <summary>
    /// One figure's placement: scaled by <paramref name="size"/>, turned, then moved to <paramref name="place"/>.
    /// </summary>
    static Matrix4x4 Figure(float size, Matrix4x4 turn, Vector3 place) =>
        Matrix4x4.CreateScale(size) * turn * Matrix4x4.CreateTranslation(place);

    /// <summary>
    /// A figure's size against a person's for a body radius at place <paramref name="i"/> of <paramref name="radii"/>: 1 when not given.
    /// </summary>
    public static float ScaleOf(IReadOnlyList<float>? radii, int i) =>
        radii is { } r && i < r.Count && r[i] > 0 ? r[i] / FormationLayout.HumanRadius : 1;

    /// <summary>
    /// Entry <paramref name="i"/> of <paramref name="scales"/>, 1 when not given.
    /// </summary>
    static float Scale(IReadOnlyList<float>? scales, int i) => scales is { } s && i < s.Count ? s[i] : 1;

    /// <summary>
    /// The turn about Y that takes the figure's front (-X) onto <paramref name="facing"/> (X, Z); none for a zero direction.
    /// </summary>
    public static Matrix4x4 Turn(Vector2 facing) =>
        facing.LengthSquared() > 1e-8f ? Matrix4x4.CreateRotationY(MathF.Atan2(facing.Y, -facing.X)) : Matrix4x4.Identity;
}
