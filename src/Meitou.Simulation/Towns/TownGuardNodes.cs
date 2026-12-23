using System.Numerics;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Towns;

/// <summary>
/// The town node map the original's bar squads are put at (<c>FUN_1409fcd20</c> via <c>FUN_14038b000</c>) and 157 Static town guard draws its
/// post from (<see cref="Posts"/>): per door of a building two "Node Guardpost" nodes (<c>FUN_14038b650</c>, called from the door's point
/// update <c>FUN_14029cc90</c>, <b>Verified</b>). The door's outer point is pushed out by 1.1 times the distance between its two points
/// (<see cref="DoorPoints"/>) and shifted 19 along the door's side axis (the way through x up) and, as a second node, 19 to the other side, each
/// on the ground there (a ray from far above). Nothing is made when a node of the list lies within 1 of the first position. A gate's door puts its
/// posts in the gate's own list instead (<c>AiSystem.GatePosts</c>). The order of the original's list is the order its doors were first updated,
/// which is not reproducible; here buildings in the town's order, doors by index (<b>engine choice</b>).
/// </summary>
public static class TownGuardNodes
{
    /// <summary>
    /// The side shift of a node and the distance within which a node counts as there already.
    /// </summary>
    const float Shift = 19, Same = 1;

    /// <summary>
    /// The nodes of the town's doors but its gates', in order. Empty when the gate knows no door.
    /// </summary>
    public static List<Vector3> Of(GameDatabase db, IEnumerable<TownBuilding> buildings, IWalkability walk) =>
        [.. Posts(db, buildings, walk).Select(p => p.Spot.Position)];

    /// <summary>
    /// The nodes of <see cref="Of"/> with the building whose door made each, as guard posts facing out of it (the list 157 Static town guard draws
    /// from, <c>FUN_14038b000</c>; docs/game/ai-tasks.md "Town goals").
    /// </summary>
    public static List<(TownBuilding Building, HomeSpot Spot)> Posts(GameDatabase db, IEnumerable<TownBuilding> buildings, IWalkability walk)
    {
        var posts = new List<(TownBuilding, HomeSpot)>();
        if (walk is not IDoorGate gate) return posts;

        foreach (var b in buildings)
        {
            if (b.Destroyed || b.IsGate || db.Find(b.BuildingId) is not { } record) continue;

            int doors = record.GetReferences("doors").Count;
            for (int i = 0; i < doors; i++)
            {
                if (gate.DoorSpotOf(record.StringId, i) is not { } local) continue;

                AddDoorPosts(posts, b, Place(local, b), b.Position, walk);
            }
        }

        return posts;
    }

    /// <summary>
    /// Appends the two guard posts of one door to <paramref name="posts"/> without allocating a LINQ projection or intermediate array.
    /// </summary>
    static void AddDoorPosts(List<(TownBuilding Building, HomeSpot Spot)> posts, TownBuilding building, DoorSpot spot, Vector3 origin,
        IWalkability walk)
    {
        var outer = DoorPoints.Outer(spot, origin);
        var way = DoorPoints.Away(spot, origin);
        float yaw = StrictMathF.Atan2(way.X, way.Y);

        // cross(way, up), the way through taken on the ground plane.
        var side = new Vector2(-way.Y, way.X) * Shift;

        var at = Grounded(outer + side, spot, walk);
        for (int k = 0; k < posts.Count; k++)
            if (Vector3.Distance(posts[k].Spot.Position, at) < Same) return;

        posts.Add((building, Node(at, yaw)));
        posts.Add((building, Node(Grounded(outer - side, spot, walk), yaw)));
    }

    /// <summary>
    /// The door's spot in the world: the building's yaw turns it (as <see cref="FixtureRegistry.DoorSpotOf"/>).
    /// </summary>
    static DoorSpot Place(DoorSpot local, TownBuilding b)
    {
        var turn = SimRotation.AroundAxis(Vector3.UnitY, b.Yaw);
        return local with
        {
            Centre = b.Position + Vector3.Transform(local.Centre, turn), Normal = Vector3.Transform(local.Normal, turn),
        };
    }

    /// <summary>
    /// The nodes of one door (its <paramref name="spot"/> in the world, <paramref name="origin"/> the building's position)
    /// added to <paramref name="nodes"/>, unless one lies within 1 of the first.
    /// </summary>
    public static void Add(List<Vector3> nodes, DoorSpot spot, Vector3 origin, IWalkability walk) =>
        nodes.AddRange(Make(nodes, spot, origin, walk).Select(n => n.Position));

    /// <summary>
    /// The two nodes of one door (see <see cref="Add"/>), facing out of the building; none when one of <paramref name="listed"/> lies within 1 of
    /// the first.
    /// </summary>
    static HomeSpot[] Make(IEnumerable<Vector3> listed, DoorSpot spot, Vector3 origin, IWalkability walk)
    {
        var outer = DoorPoints.Outer(spot, origin);
        var way = DoorPoints.Away(spot, origin);
        float yaw = StrictMathF.Atan2(way.X, way.Y);

        // cross(way, up), the way through taken on the ground plane.
        var side = new Vector2(-way.Y, way.X) * Shift;

        var at = Grounded(outer + side, spot, walk);
        foreach (var n in listed)
            if (Vector3.Distance(n, at) < Same) return [];

        return [Node(at, yaw), Node(Grounded(outer - side, spot, walk), yaw)];
    }

    /// <summary>
    /// A guard post node at <paramref name="at"/> facing <paramref name="yaw"/>.
    /// </summary>
    static HomeSpot Node(Vector3 at, float yaw) => new(HomeSpotKind.Guard, at, yaw) { NodeType = 2 };

    /// <summary>
    /// A node at <paramref name="at"/> on the ground by the door: each node's own ray down from far above (<c>FUN_1409b3e10</c>, terrain and
    /// floor-0 building parts) gives its Y, not the door point's.
    /// </summary>
    static Vector3 Grounded(Vector2 at, DoorSpot spot, IWalkability walk) => new(at.X, walk.GroundHeight(at.X, at.Y, spot.Centre.Y), at.Y);
}