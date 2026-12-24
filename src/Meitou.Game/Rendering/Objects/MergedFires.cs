using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Identical outdoor fires standing close together drawn as one lamp of their summed light (docs/render-lights.md "Crowded fires"): a lit fragment
/// shades every lamp of its grid cell, so a patch of dozens of campfires cost dozens of lamps a fragment. Grouped by world position alone, so a
/// merged lamp is the same one in every cell. Filled anew each frame by <see cref="WorldLamps"/>.
/// </summary>
internal sealed class MergedFires
{
    /// <summary>
    /// The side of the world-aligned cube whose identical fires merge, as a share of their light's reach (a campfire's 140: 35 units; a torch's 70:
    /// 17.5): no fire is drawn further than the cube's diagonal from where it stands.
    /// </summary>
    public const float CubePerReach = 0.25f;

    /// <summary>
    /// The fewest identical fires in a cube that merge; a single fire or a pair is drawn as it stands.
    /// </summary>
    public const int Crowd = 3;

    /// <summary>
    /// The most merged lamps kept for reuse before the store starts over.
    /// </summary>
    const int MaxStored = 4096;

    /// <summary>
    /// What fires must share to merge: the cube, and everything that decides their light.
    /// </summary>
    readonly record struct Kind(int X, int Y, int Z, Vector3 Colour, float Radius, float Intensity, WorldLightEffect Effect, float Factor);

    /// <summary>
    /// The fires of one kind noted this frame: the first of them, their places from it summed, their power factor and number.
    /// </summary>
    record struct Group(WorldLight First, Vector3 Offsets, float Factor, int Count);

    /// <summary>
    /// This frame's group of each kind, by its index in <see cref="_groups"/>.
    /// </summary>
    readonly Dictionary<Kind, int> _groupOf = [];

    /// <summary>
    /// This frame's groups.
    /// </summary>
    readonly List<Group> _groups = [];

    /// <summary>
    /// The group of each noted candidate, in the order noted (-1: not a fire that can merge).
    /// </summary>
    readonly List<int> _groupAt = [];

    /// <summary>
    /// This frame's merged lamps: each with the fires it stands for and their power factor.
    /// </summary>
    readonly List<(WorldLight Light, int Fires, float Factor)> _merged = [];

    /// <summary>
    /// The merged lamps made so far, by what sets them: the same lamp is handed out every frame, as the lamp tiles know a lamp by its object.
    /// </summary>
    readonly Dictionary<(Vector3 Position, Vector3 Colour, float Radius, float Intensity, WorldLightEffect Effect), WorldLight> _stored = [];

    /// <summary>
    /// This frame's merged lamp <paramref name="i"/> of <see cref="Count"/>.
    /// </summary>
    public (WorldLight Light, int Fires, float Factor) this[int i] => _merged[i];

    /// <summary>
    /// How many merged lamps this frame has.
    /// </summary>
    public int Count => _merged.Count;

    /// <summary>
    /// How many fires this frame's merged lamps stand for.
    /// </summary>
    public int Fires { get; private set; }

    /// <summary>
    /// Forgets the last frame's fires.
    /// </summary>
    public void Clear()
    {
        _groupOf.Clear();
        _groups.Clear();
        _groupAt.Clear();
        _merged.Clear();
        Fires = 0;
    }

    /// <summary>
    /// Notes the next candidate lamp, lit at <paramref name="factor"/> of its power. Only an open fire outdoors can merge: a lamp bounded by a room
    /// stays its own.
    /// </summary>
    public void Note(WorldLight l, bool outdoors, float factor)
    {
        if (!outdoors || !l.OpenFire || l.Type != WorldLightType.Point)
        {
            _groupAt.Add(-1);
            return;
        }

        var cube = l.Position / (l.Radius * CubePerReach);
        var kind = new Kind((int)MathF.Floor(cube.X), (int)MathF.Floor(cube.Y), (int)MathF.Floor(cube.Z), l.Colour, l.Radius, l.Intensity, l.Effect,
            factor);
        if (!_groupOf.TryGetValue(kind, out int g))
        {
            _groupOf[kind] = g = _groups.Count;
            _groups.Add(new Group(l, default, factor, 0));
        }

        ref var group = ref CollectionsMarshal.AsSpan(_groups)[g];
        group.Offsets += l.Position - group.First.Position;   // from the first fire: the world's coordinates are too large to sum in floats
        group.Count++;
        _groupAt.Add(g);
    }

    /// <summary>
    /// Makes the merged lamps of the crowded groups, at their fires' mean place. False when nothing merged.
    /// </summary>
    public bool Merge()
    {
        foreach (var group in _groups)
        {
            if (group.Count < Crowd) continue;

            var centre = group.First.Position + group.Offsets / group.Count;
            _merged.Add((LampAt(group.First, centre), group.Count, group.Factor));
            Fires += group.Count;
        }

        return _merged.Count > 0;
    }

    /// <summary>
    /// Whether the candidate noted <paramref name="i"/>th is now part of a merged lamp.
    /// </summary>
    public bool Absorbed(int i) => _groupAt[i] >= 0 && _groups[_groupAt[i]].Count >= Crowd;

    /// <summary>
    /// The lamp like <paramref name="fire"/> at <paramref name="position"/>, of no placement (so of no emitter).
    /// </summary>
    WorldLight LampAt(WorldLight fire, Vector3 position)
    {
        var key = (position, fire.Colour, fire.Radius, fire.Intensity, fire.Effect);
        if (_stored.TryGetValue(key, out var lamp)) return lamp;
        if (_stored.Count >= MaxStored) _stored.Clear();

        return _stored[key] = fire with { Position = position, PlacementId = "" };
    }
}
