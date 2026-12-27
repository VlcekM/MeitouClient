using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Which way a door leads: its middle and the way from its inner marker to its outer one, both in plan (docs/game/pathfinding.md, "Door markers").
/// </summary>
internal readonly record struct DoorSide(Vector2 At, Vector2 Outward)
{
    /// <summary>
    /// Whether <paramref name="point"/> lies on the door's outer side.
    /// </summary>
    public bool IsOutside(Vector3 point) => Vector2.Dot(new Vector2(point.X, point.Z) - At, Outward) > 0;
}

/// <summary>
/// The floor before the doors of one interior (polygons [<paramref name="first"/>, <paramref name="first"/> + <paramref name="count"/>) of the
/// combined mesh): what lies on a door's outer side (<paramref name="sides"/>, by door id) and is reached without crossing a door. Floor that also
/// touches the inner side of any door, or a door whose side is not known, is a room: it is never given.
/// </summary>
internal sealed class DoorPassages(
    List<Vector3> v,
    List<int[]> polygons,
    List<int[]> neighbours,
    List<List<int>?> links,
    List<byte> areas,
    List<int> doorOf,
    List<string> doorIds,
    int first,
    int count,
    IReadOnlyDictionary<string, DoorSide>? sides)
{
    /// <summary>
    /// The rooms: the floor reached from the inner side of the interior's doors without crossing a door; made when first asked for.
    /// </summary>
    HashSet<int>? _rooms;

    /// <summary>
    /// The passage before the door with polygons <paramref name="door"/>; empty when there is none, or when it is open to a room some other way.
    /// </summary>
    public List<int> Before(List<int> door)
    {
        _rooms ??= Reached(Beside(Enumerable.Range(first, count).Where(p => areas[p] == NavArea.Door), outside: false));

        return [.. Reached(Beside(door, outside: true).Where(p => !_rooms.Contains(p)))];
    }

    /// <summary>
    /// The floor polygons that touch the door polygons <paramref name="door"/> on their outer side, or on the inner one.
    /// </summary>
    IEnumerable<int> Beside(IEnumerable<int> door, bool outside)
    {
        foreach (int p in door)
        {
            DoorSide? side = doorOf[p] >= 0 && sides is not null && sides.TryGetValue(doorIds[doorOf[p]], out var s) ? s : null;
            foreach (var (edge, n) in Next(p))
            {
                var middle = (v[polygons[p][edge]] + v[polygons[p][(edge + 1) % polygons[p].Length]]) / 2;
                if (side?.IsOutside(middle) == true == outside) yield return n;
            }
        }
    }

    /// <summary>
    /// <paramref name="starts"/> and the floor reached from them without crossing a door.
    /// </summary>
    HashSet<int> Reached(IEnumerable<int> starts)
    {
        var reached = starts.ToHashSet();
        var queue = new Queue<int>(reached);
        while (queue.Count > 0)
        {
            foreach (var (_, n) in Next(queue.Dequeue()))
            {
                if (reached.Add(n)) queue.Enqueue(n);
            }
        }

        return reached;
    }

    /// <summary>
    /// The interior's floor polygons next to polygon <paramref name="p"/>, doors left out, each with the edge of it that leads there: its
    /// neighbours and the links inside the interior.
    /// </summary>
    IEnumerable<(int Edge, int Polygon)> Next(int p)
    {
        for (int e = 0; e < neighbours[p].Length; e++)
        {
            if (IsFloor(neighbours[p][e])) yield return (e, neighbours[p][e]);
        }

        if (links[p] is not { } l) yield break;

        for (int i = 0; i < l.Count; i += 2)
        {
            if (IsFloor(l[i + 1])) yield return (l[i], l[i + 1]);
        }
    }

    /// <summary>
    /// Whether <paramref name="n"/> is a walkable polygon of the interior and no door.
    /// </summary>
    bool IsFloor(int n) => n >= first && n < first + count && areas[n] != NavArea.Null && areas[n] != NavArea.Door;
}
