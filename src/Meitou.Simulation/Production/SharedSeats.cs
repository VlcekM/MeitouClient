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
/// every sitter on the seat's origin; every base seat holds one, so the original's seats are sat on as before.
/// </summary>
sealed class SharedSeats(SeatBeds records)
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
    /// Where the character at <paramref name="slot"/> sits and the way it faces: the use node nearest it that no other sitter of the seat is on (a
    /// seated one is on its own, so it stays), turned from <paramref name="facing"/>, a lone sitter's, by the node's own yaw. Null for an ordinary
    /// seat and when every node is taken: the seat's origin. Serial phases only, so two never take one node.
    /// </summary>
    public (Vector3 At, float Yaw)? SpotFor(World world, int slot, BuildSite site, MachineData data, float facing)
    {
        if (NodesOf(site, data) is not { } nodes) return null;

        var turn = SimRotation.AroundY(PlacementYaw(world, site));
        Span<bool> taken = nodes.Length <= StackNodes ? stackalloc bool[nodes.Length] : new bool[nodes.Length];
        MarkTaken(world.Characters, slot, site, nodes, turn, taken);

        int best = -1;
        float bestDistance = float.MaxValue;
        var from = world.Characters.Next[slot].Position;
        for (int i = 0; i < nodes.Length; i++)
        {
            float d = Vector3.DistanceSquared(Place(site, nodes[i], turn), from);
            if (!taken[i] && d < bestDistance) (best, bestDistance) = (i, d);
        }

        if (best < 0) return null;

        return (Place(site, nodes[best], turn), MathF.IEEERemainder(facing + nodes[best].Yaw, MathF.Tau));
    }

    /// <summary>
    /// The seat's use nodes when its sitters each have one; null for an ordinary seat.
    /// </summary>
    UseNode[]? NodesOf(BuildSite site, MachineData data) =>
        data.IsSeat && data.MaxOperators > 1 && records.NodesOf(site.Record) is { Length: > 1 } nodes ? nodes : null;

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
