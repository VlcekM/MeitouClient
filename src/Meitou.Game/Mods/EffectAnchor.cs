using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// What an <see cref="EffectAnchor"/> follows.
/// </summary>
public enum EffectAnchorKind
{
    /// <summary>
    /// A fixed world point.
    /// </summary>
    Point,
    /// <summary>
    /// A bone of a character, as drawn.
    /// </summary>
    Bone,
    /// <summary>
    /// The melee weapon a character holds drawn, as drawn.
    /// </summary>
    Weapon,
    /// <summary>
    /// A player-built or nest building (<c>WorldSnapshot.Buildings</c>, <c>NestBuildings</c>).
    /// </summary>
    Building,
    /// <summary>
    /// A bolt in flight or stuck in the ground (<c>WorldSnapshot.Projectiles</c>), as drawn.
    /// </summary>
    Projectile,
    /// <summary>
    /// A world point the mod moves, known by its name: a renewal at another point moves the effect there (a burning wreck carried along).
    /// </summary>
    Tracked,
}

/// <summary>
/// Where a code mod's display-only effect plays and how it is turned and scaled (docs/modding.md "Visual effects"): the particle system's origin at
/// the anchor's point, its axes turned to the anchor's frame and its emitters' places scaled by <see cref="Stretch"/>. Made with <see cref="At"/>,
/// <see cref="Bone"/>, <see cref="Weapon"/>, <see cref="Building"/>, <see cref="Projectile"/> or <see cref="Tracked"/>; two anchors made alike but
/// for their scale (<see cref="Scaled"/>, <see cref="Sized"/>, <see cref="Pulsing"/>) are the same key of <see cref="ModContext.KeepEffect"/> and
/// <see cref="ModContext.KeepTrail"/>, so a renewal changes the scale in place.
/// </summary>
public readonly record struct EffectAnchor
{
    /// <summary>
    /// The chest bone, where a character's effect plays when the mod names no bone.
    /// </summary>
    public const string ChestBone = "Bip01 Spine2";

    /// <summary>
    /// What it follows.
    /// </summary>
    public EffectAnchorKind Kind { get; init; }

    /// <summary>
    /// A point anchor's world point; a bone's, weapon's, building's or bolt's offset in its frame.
    /// </summary>
    public Vector3 Offset { get; init; }

    /// <summary>
    /// The turn in the anchor's frame (null: none).
    /// </summary>
    public Quaternion? Turn { get; init; }

    /// <summary>
    /// The character of a bone or weapon anchor.
    /// </summary>
    public CharacterId Character { get; init; }

    /// <summary>
    /// A bone anchor's bone, a building anchor's id.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The scale of the system's emitters (null: the anchor's own, 1 but for a weapon, whose blade sets it).
    /// </summary>
    public float? Stretch { get; init; }

    /// <summary>
    /// A projectile anchor's bolt (<c>ProjectileSnapshot.Id</c>).
    /// </summary>
    public int ProjectileId { get; init; }

    /// <summary>
    /// A weapon anchor's blade, in [0, <see cref="MaxBlade"/>] (<see cref="OnBlade"/>): 0 the one in the hands, then the held blades a mod's look
    /// shows elsewhere (a second blade in the other hand), in the look's order.
    /// </summary>
    public int Blade { get; init; }

    /// <summary>
    /// The highest <see cref="Blade"/>.
    /// </summary>
    public const int MaxBlade = 3;

    /// <summary>
    /// A factor on the stretch, the anchor's own or <see cref="Stretch"/> (null: 1).
    /// </summary>
    public float? Size { get; init; }

    /// <summary>
    /// How far the size swings either way while pulsing, a share of it in [0, 1) (0: no pulse).
    /// </summary>
    public float PulseAmount { get; init; }

    /// <summary>
    /// The seconds of one pulse (with <see cref="PulseAmount"/>).
    /// </summary>
    public float PulseSeconds { get; init; }

    /// <summary>
    /// Whether the particles are lit by the scene's light (<see cref="Lit"/>).
    /// </summary>
    public bool SceneLit { get; init; }

    /// <summary>
    /// Whether the scene-lit particles let the light through (<see cref="LitTranslucent"/>).
    /// </summary>
    public bool SceneTranslucent { get; init; }

    /// <summary>
    /// Whether the particles bypass low-resolution downscaling (<see cref="AtFullResolution"/>).
    /// </summary>
    public bool FullResolution { get; init; }

    /// <summary>
    /// A fixed world point, turned by <paramref name="turn"/>.
    /// </summary>
    public static EffectAnchor At(Vector3 point, Quaternion? turn = null) =>
        new() { Kind = EffectAnchorKind.Point, Offset = point, Turn = turn };

    /// <summary>
    /// A world point the mod moves, named <paramref name="name"/> (unique among the mod's): kept effects and trails on it are keyed by the name
    /// alone, so renewing one at another <paramref name="point"/> or <paramref name="turn"/> moves it there.
    /// </summary>
    public static EffectAnchor Tracked(string name, Vector3 point, Quaternion? turn = null) =>
        new() { Kind = EffectAnchorKind.Tracked, Name = name, Offset = point, Turn = turn };

    /// <summary>
    /// The character's <paramref name="bone"/> (e.g. <c>Bip01 Head</c>), position and turn, moved by <paramref name="offset"/> and turned by
    /// <paramref name="turn"/> in the bone's frame.
    /// </summary>
    public static EffectAnchor Bone(CharacterId on, string bone, Vector3 offset = default, Quaternion? turn = null) =>
        new() { Kind = EffectAnchorKind.Bone, Character = on, Name = bone, Offset = offset, Turn = turn };

    /// <summary>
    /// The melee weapon the character holds drawn: the origin at the weapon's hilt end, +Y along the blade, scaled so 8.5 units span the weapon.
    /// </summary>
    public static EffectAnchor Weapon(CharacterId on) => new() { Kind = EffectAnchorKind.Weapon, Character = on };

    /// <summary>
    /// A point on the melee weapon the character holds drawn: <see cref="Weapon(CharacterId)"/> moved by <paramref name="offset"/> and turned by
    /// <paramref name="turn"/> in the weapon's frame, the offset in its units (8.5 along +Y is the tip, whatever the weapon's length).
    /// </summary>
    public static EffectAnchor Weapon(CharacterId on, Vector3 offset, Quaternion? turn = null) =>
        new() { Kind = EffectAnchorKind.Weapon, Character = on, Offset = offset, Turn = turn };

    /// <summary>
    /// A player-built or nest building by its instance id (<c>BuildingSnapshot.Id</c>), its origin and turn, moved by <paramref name="offset"/>
    /// and turned by <paramref name="turn"/> in its frame.
    /// </summary>
    public static EffectAnchor Building(string id, Vector3 offset = default, Quaternion? turn = null) =>
        new() { Kind = EffectAnchorKind.Building, Name = id, Offset = offset, Turn = turn };

    /// <summary>
    /// A bolt by its id (<c>ProjectileSnapshot.Id</c>) as drawn, in flight or stuck in the ground: the origin at its nose, +Y along its flight,
    /// moved by <paramref name="offset"/> and turned by <paramref name="turn"/> in that frame.
    /// </summary>
    public static EffectAnchor Projectile(int id, Vector3 offset = default, Quaternion? turn = null) =>
        new() { Kind = EffectAnchorKind.Projectile, ProjectileId = id, Offset = offset, Turn = turn };

    /// <summary>
    /// This weapon anchor on the character's held blade <paramref name="blade"/> (in [0, <see cref="MaxBlade"/>]) instead of the one in its hands:
    /// 1 is a second blade a mod draws held elsewhere, e.g. in the other hand. Not there while the character holds no such blade.
    /// </summary>
    public EffectAnchor OnBlade(int blade) => this with { Blade = blade };

    /// <summary>
    /// This anchor with its emitters scaled by <paramref name="stretch"/> (in (0, 100]) in place of its own stretch.
    /// </summary>
    public EffectAnchor Scaled(float stretch) => this with { Stretch = stretch };

    /// <summary>
    /// This anchor with its stretch (its own, a weapon's blade length, or <see cref="Scaled"/>'s) times <paramref name="factor"/> (in (0, 100]).
    /// </summary>
    public EffectAnchor Sized(float factor) => this with { Size = factor };

    /// <summary>
    /// This anchor with its size swinging by <paramref name="amount"/> (a share in [0, 1)) either way, once every <paramref name="seconds"/> (in
    /// [0.05, 60]), from the start of the effect or trail.
    /// </summary>
    public EffectAnchor Pulsing(float amount, float seconds) => this with { PulseAmount = amount, PulseSeconds = seconds };

    /// <summary>
    /// The anchor with its particles lit by the scene's light as dust or spray is (the sun through them, darker in shade), not by their own
    /// colour alone: for the ground's dust (<see cref="ModContext.GroundEffect"/>), smoke and spray; not for fire or sparks.
    /// </summary>
    public EffectAnchor Lit() => this with { SceneLit = true };

    /// <summary>
    /// <see cref="Lit"/> for a medium the light goes through (thrown water): a shadow over it darkens it far less, so spray beside the body that
    /// shades it stays bright.
    /// </summary>
    public EffectAnchor LitTranslucent() => this with { SceneLit = true, SceneTranslucent = true };

    /// <summary>
    /// The anchor with its particles drawn at full resolution (skipping low-resolution particle target downscaling for crisp hero bursts).
    /// </summary>
    public EffectAnchor AtFullResolution() => this with { FullResolution = true };

    /// <summary>
    /// The anchor without its scale (and a tracked point's without its place): what a kept effect or trail is keyed by.
    /// </summary>
    internal EffectAnchor Key => Kind == EffectAnchorKind.Tracked
        ? this with { Offset = default, Turn = null, Stretch = null, Size = null, PulseAmount = 0, PulseSeconds = 0 }
        : this with { Stretch = null, Size = null, PulseAmount = 0, PulseSeconds = 0 };

    /// <summary>
    /// The size factor at <paramref name="seconds"/> since the start: <see cref="Size"/> times the pulse.
    /// </summary>
    internal float SizeAt(double seconds)
    {
        float size = Size ?? 1;
        if (PulseAmount <= 0 || PulseSeconds <= 0) return size;

        return size * (1 + PulseAmount * (float)Math.Sin(2 * Math.PI * seconds / PulseSeconds));
    }
}
