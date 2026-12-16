using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Production;

/// <summary>
/// The places of a seat that holds more than one (Meitou, engine choice; docs/game/ai-tasks.md "Shared seats"): with <c>max operators</c> above 1
/// and two or more use nodes, each sitter sits at a node of its own, as a shared bed's sleepers lie (docs/game/locks.md "Beds"). The original puts
/// every sitter on the seat's origin; every base seat holds one, so the original's seats are sat on as before. A code mod's seat
/// (<see cref="FurnitureUse"/>) puts even a lone sitter on a node, picked by priority then distance (<see cref="FurnitureNodes"/>), its private
/// nodes only for its owner's faction; its <c>max operators</c> still caps the sitters.
/// </summary>
sealed class SharedSeats(SeatBeds records, Func<string, FurnitureUse?> furniture)
{
    /// <summary>
    /// The squared distance within which a sitter is on a node: it is put exactly there, so only rounding counts.
    /// </summary>
    const float OnNodeSq = 0.01f;

    /// <summary>
    /// The most nodes whose taken marks go on the stack.
    /// </summary>
    const int StackNodes = 256;

    /// <summary>
    /// How many can sit on the seat at once, each at a place of its own: its <c>max operators</c>, at most its use nodes; 1 for an ordinary seat.
    /// </summary>
    public int Places(BuildSite site, MachineData data) => NodesOf(site, data) is { } nodes ? Math.Min(data.MaxOperators, nodes.Length) : 1;

    /// <summary>
    /// Whether a character of <paramref name="faction"/> may sit on the seat: any seat but a mod's whose every node is private to another faction.
    /// </summary>
    public bool Lets(BuildSite site, MachineData data, int faction) =>
        NodesOf(site, data) is not { } nodes || FurnitureNodes.LetsAny(furniture(site.Record), nodes.Length, faction, site.Owner);

    /// <summary>
    /// Where the character at <paramref name="slot"/> sits, the way it faces and its node: a seated one stays on its own; else of the use nodes no
    /// other sitter of the seat is on and its faction may use, the one <see cref="FurnitureNodes.Pick"/> takes, turned from
    /// <paramref name="facing"/>, a lone sitter's, by the node's own yaw. Null for an ordinary seat and when no node is left: the seat's origin.
    /// Serial phases only, so two never take one node.
    /// </summary>
    public (Vector3 At, float Yaw, int Node)? SpotFor(World world, int slot, BuildSite site, MachineData data, float facing)
    {
        if (NodesOf(site, data) is not { } nodes) return null;

        var use = furniture(site.Record);
        var turn = SimRotation.AroundY(PlacementYaw(world, site));
        Span<bool> taken = nodes.Length <= StackNodes ? stackalloc bool[nodes.Length] : new bool[nodes.Length];
        MarkTaken(world.Characters, slot, site, nodes, turn, taken);

        var from = world.Characters.Next[slot].Position;
        int faction = world.Characters.Cold(slot)?.Faction ?? -1;

        // A seated one keeps its node, though a free one of a lower priority level opened since.
        for (int i = 0; i < nodes.Length; i++)
            if (!taken[i] && Vector3.DistanceSquared(Place(site, nodes[i], turn), from) < OnNodeSq) return Spot(site, nodes, turn, facing, i);

        Span<float> distance = nodes.Length <= StackNodes ? stackalloc float[nodes.Length] : new float[nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            distance[i] = taken[i] || !FurnitureNodes.Lets(use, i, faction, site.Owner)
                ? float.PositiveInfinity
                : Vector3.DistanceSquared(Place(site, nodes[i], turn), from);
        }

        int best = FurnitureNodes.Pick(use, distance);
        return best < 0 ? null : Spot(site, nodes, turn, facing, best);
    }

    /// <summary>
    /// Node <paramref name="i"/>'s place, the facing a sitter there takes, and the node.
    /// </summary>
    static (Vector3 At, float Yaw, int Node) Spot(BuildSite site, UseNode[] nodes, Matrix4x4 turn, float facing, int i) =>
        (Place(site, nodes[i], turn), MathF.IEEERemainder(facing + nodes[i].Yaw, MathF.Tau), i);

    /// <summary>
    /// The use node a sitter at <paramref name="at"/> is on, -1 for none (an ordinary seat, or not on one).
    /// </summary>
    public int NodeAt(World world, BuildSite site, MachineData data, Vector3 at)
    {
        if (NodesOf(site, data) is not { } nodes) return -1;

        var turn = SimRotation.AroundY(PlacementYaw(world, site));
        for (int i = 0; i < nodes.Length; i++)
            if (Vector3.DistanceSquared(Place(site, nodes[i], turn), at) < OnNodeSq) return i;
        return -1;
    }

    /// <summary>
    /// The seat's use nodes when its sitters each have one (a mod's seat with any, a seat for two or more with two or more); null for an ordinary seat.
    /// </summary>
    UseNode[]? NodesOf(BuildSite site, MachineData data)
    {
        if (!data.IsSeat || records.NodesOf(site.Record) is not { Length: > 0 } nodes) return null;
        if (furniture(site.Record) is not null) return nodes;

        return data.MaxOperators > 1 && nodes.Length > 1 ? nodes : null;
    }

    /// <summary>
    /// The furniture's own facing, which its nodes turn with: a town seat's site has its sitter's facing, turned to the table.
    /// </summary>
    static float PlacementYaw(World world, BuildSite site) =>
        world.Fixtures.FindSeat(site.Id)?.PlacementYaw ?? TownBuildings.YawOf(site.Rotation);

    /// <summary>
    /// A node's place in the world.
    /// </summary>
    static Vector3 Place(BuildSite site, UseNode node, Matrix4x4 turn) => site.Position + Vector3.Transform(node.At, turn);

    /// <summary>
    /// Marks the nodes the seat's other operators are on.
    /// </summary>
    static void MarkTaken(CharacterTable table, int slot, BuildSite site, UseNode[] nodes, Matrix4x4 turn, Span<bool> taken)
    {
        for (int other = 0; other < table.HighWater; other++)
        {
            ref readonly var n = ref table.Next[other];
            if (other == slot || !n.Alive || n.Task != (byte)CharacterTask.Operate || table.Cold(other)?.OperateSite != site.Id) continue;

            for (int i = 0; i < nodes.Length; i++)
                taken[i] |= Vector3.DistanceSquared(Place(site, nodes[i], turn), n.Position) < OnNodeSq;
        }
    }
}
