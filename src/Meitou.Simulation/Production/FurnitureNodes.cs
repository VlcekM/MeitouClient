namespace Meitou.Simulation.Production;

/// <summary>
/// The one rule by which a user of furniture with several use nodes picks its node (Meitou, docs/modding.md "Furniture use"): of the nodes left in,
/// the lowest <see cref="FurnitureNode.Priority"/> level, then the nearest. Shared by beds, seats and machines.
/// </summary>
static class FurnitureNodes
{
    /// <summary>
    /// The index of the node to take, -1 when every node is left out: <paramref name="distanceSq"/> holds each node's squared distance from the
    /// user, or a value that is not finite for a node left out (taken, private to another faction). Without <paramref name="use"/> every node is
    /// level 0, so the nearest is taken.
    /// </summary>
    internal static int Pick(FurnitureUse? use, ReadOnlySpan<float> distanceSq)
    {
        int best = -1, bestLevel = int.MaxValue;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < distanceSq.Length; i++)
        {
            float d = distanceSq[i];
            if (!float.IsFinite(d)) continue;

            int level = use?.Node(i).Priority ?? 0;
            if (level < bestLevel || level == bestLevel && d < bestDistance) (best, bestLevel, bestDistance) = (i, level, d);
        }

        return best;
    }

    /// <summary>
    /// Whether a character of <paramref name="faction"/> may use node <paramref name="node"/> of furniture owned by <paramref name="owner"/>: any node
    /// but a private one (<see cref="FurnitureNode.Private"/>), which only the owner's faction uses.
    /// </summary>
    internal static bool Lets(FurnitureUse? use, int node, int faction, int owner) => use is null || !use.Node(node).Private || faction == owner;

    /// <summary>
    /// Whether any node of <paramref name="count"/> lets a character of <paramref name="faction"/> in (<see cref="Lets"/>).
    /// </summary>
    internal static bool LetsAny(FurnitureUse? use, int count, int faction, int owner)
    {
        for (int i = 0; i < count; i++)
            if (Lets(use, i, faction, owner)) return true;
        return false;
    }

    /// <summary>
    /// The clip a user at node <paramref name="node"/> plays: the node's own (<see cref="FurnitureNode.Clip"/>), else <paramref name="clip"/>.
    /// </summary>
    internal static string? ClipAt(FurnitureUse? use, int node, string? clip) => node >= 0 && use?.Node(node).Clip is { Length: > 0 } own ? own : clip;
}
