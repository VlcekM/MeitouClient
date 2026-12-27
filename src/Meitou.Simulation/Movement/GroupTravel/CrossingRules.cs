using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// Places a search may not go through: narrow crossings at spots that stopped a walker, buildings that keep out an animal of the group, and all that
/// lies farther than <see cref="Reach"/> from <see cref="Middle"/>.
/// </summary>
sealed class CrossingRules : RouteGuide
{
    /// <summary>
    /// A crossing wider than this is not closed: there is room beside the spot.
    /// </summary>
    const float WideCrossing = 40;

    /// <summary>
    /// The most a spot may lie above or below a crossing to be on its floor.
    /// </summary>
    const float SameFloor = 40;

    /// <summary>
    /// The spots that stopped a walker.
    /// </summary>
    public List<Vector3> Snags { get; } = [];

    /// <summary>
    /// How near one of <see cref="Snags"/> a crossing is closed.
    /// </summary>
    public float SnagReach { get; set; }

    /// <summary>
    /// The buildings kept out of.
    /// </summary>
    public HashSet<string> Buildings { get; } = [];

    /// <summary>
    /// The place the search keeps near.
    /// </summary>
    public Vector2 Middle { get; init; }

    /// <summary>
    /// How far from <see cref="Middle"/> it may go, in units; 0: anywhere.
    /// </summary>
    public float Reach { get; init; }

    /// <inheritdoc/>
    public override bool Allows(NavQuery query, NavRef to, Vector3 left, Vector3 right)
    {
        var (a, b) = (new Vector2(left.X, left.Z), new Vector2(right.X, right.Z));
        if (Reach > 0 && Vector2.DistanceSquared((a + b) / 2, Middle) > Reach * Reach) return false;

        var mesh = query.World.Mesh(to.Zone);
        if (Buildings.Count > 0 && mesh.BuildingOf is { } of && of[to.Polygon] is var inside and >= 0 && Buildings.Contains(mesh.BuildingIds![inside]))
            return false;

        return Snags.Count == 0 || !NearSnag(mesh, to.Polygon) || Vector2.Distance(a, b) > WideCrossing || !AtSnag(a, b, left.Y);
    }

    /// <summary>
    /// Whether a polygon lies by one of <see cref="Snags"/>.
    /// </summary>
    bool NearSnag(ZoneNavMesh mesh, int polygon)
    {
        foreach (var s in Snags)
            if (mesh.DistanceXz(polygon, s.X, s.Z) <= SnagReach) return true;

        return false;
    }

    /// <summary>
    /// Whether the crossing from <paramref name="a"/> to <paramref name="b"/> lies by one of <see cref="Snags"/>.
    /// </summary>
    bool AtSnag(Vector2 a, Vector2 b, float height)
    {
        foreach (var s in Snags)
            if (MathF.Abs(s.Y - height) < SameFloor && SharedWay.SegmentDistance(new(s.X, s.Z), a, b, out _) <= SnagReach) return true;

        return false;
    }
}
