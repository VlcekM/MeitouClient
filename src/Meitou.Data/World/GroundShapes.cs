using System.Collections.Concurrent;
using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// The placed buildings' group-9 surfaces a ground ray meets (<see cref="BuildingShape.GroundTriangles"/>), read once per placement id, record id,
/// place and state, with the X/Z box round each; with <see cref="Roofs"/> the surfaces the weather's shelter ray meets instead
/// (<see cref="BuildingShape.RoofTriangles"/>). Safe from several threads.
/// </summary>
public sealed class GroundShapes(GameDatabase db, InteriorCollisions collisions)
{
    /// <summary>
    /// Whether these are the surfaces of groups 23..26 (<see cref="BuildingShape.RoofTriangles"/>) in place of the group-9 ones.
    /// </summary>
    public bool Roofs { get; init; }

    /// <summary>
    /// The shapes read, by placement id, record id, place and whether the building is a ruin.
    /// </summary>
    readonly ConcurrentDictionary<(string Id, string Record, Vector3 Position, Quaternion Rotation, bool Destroyed), Shape> _shapes = new();

    /// <summary>
    /// A placed building's triangles and the X/Z box round them.
    /// </summary>
    sealed record Shape(Vector3[] Corners, Vector2 Min, Vector2 Max);

    /// <summary>
    /// Where a ground ray cast straight down over <paramref name="at"/> (X, Z) from height <paramref name="from"/> meets the placed building's group-9
    /// surfaces first; null when none lies under it. The building is read the first time it is asked for as that record at that place in that state.
    /// </summary>
    public GroundHit? Hit(GameRecord building, string id, Vector3 position, Quaternion rotation, bool destroyed, Vector2 at,
        float from = float.PositiveInfinity)
    {
        var shape = ShapeOf(building, id, position, rotation, destroyed);
        if (at.X < shape.Min.X || at.Y < shape.Min.Y || at.X > shape.Max.X || at.Y > shape.Max.Y) return null;

        return BuildingShape.TopOf(shape.Corners, at, from);
    }

    /// <summary>
    /// The signature before <c>from</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public GroundHit? Hit(GameRecord building, string id, Vector3 position, Quaternion rotation, bool destroyed, Vector2 at) =>
        Hit(building, id, position, rotation, destroyed, at, float.PositiveInfinity);

    /// <summary>
    /// The X/Z box round the placed building's group-9 surfaces: a ground ray outside it meets none of them. Its lowest corner is above its highest
    /// for a building without any.
    /// </summary>
    public (Vector2 Min, Vector2 Max) Box(GameRecord building, string id, Vector3 position, Quaternion rotation, bool destroyed)
    {
        var shape = ShapeOf(building, id, position, rotation, destroyed);
        return (shape.Min, shape.Max);
    }

    /// <summary>
    /// The placed building's shape, read the first time it is asked for.
    /// </summary>
    Shape ShapeOf(GameRecord building, string id, Vector3 position, Quaternion rotation, bool destroyed) =>
        _shapes.GetOrAdd((id, building.StringId, position, rotation, destroyed), _ => Read(building, id, position, rotation, destroyed));

    /// <summary>
    /// Reads a placed building's triangles and their X/Z box.
    /// </summary>
    Shape Read(GameRecord building, string id, Vector3 position, Quaternion rotation, bool destroyed)
    {
        var corners = Roofs
            ? BuildingShape.RoofTriangles(db, building, id, position, rotation, destroyed, collisions)
            : BuildingShape.GroundTriangles(db, building, id, position, rotation, destroyed, collisions);
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var c in corners)
        {
            min = Vector2.Min(min, new Vector2(c.X, c.Z));
            max = Vector2.Max(max, new Vector2(c.X, c.Z));
        }

        return new Shape(corners, min, max);
    }
}
