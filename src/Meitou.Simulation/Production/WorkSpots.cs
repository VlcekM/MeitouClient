using System.Numerics;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Production;

/// <summary>
/// Which operator holds which use node of a machine that gives each one a spot of its own (Meitou, docs/game/buildings-production.md "Work
/// spots"): only a code mod's furniture (<see cref="FurnitureUse"/>). The original walks every operator to the use node nearest it, so two can
/// work standing in one another, and every other machine keeps that. A hold lasts while its holder runs the operate task on the machine; not saved
/// or hashed: an operator standing on a free node takes that one first, as a seat's sitter and a bed's sleeper keep theirs, so after a load each
/// takes again the node it stood at, whatever its priority level.
/// </summary>
sealed class WorkSpots
{
    /// <summary>
    /// The most nodes whose distances go on the stack.
    /// </summary>
    const int StackNodes = 256;

    /// <summary>
    /// The squared X/Z distance within which an operator stands on a node: it is put exactly there (<c>StandAtWork</c>), so only rounding counts.
    /// </summary>
    const float OnNodeSq = 0.01f;

    /// <summary>
    /// Each machine's node holders by node index (<see cref="CharacterId.None"/>: free), by site id.
    /// </summary>
    readonly Dictionary<string, CharacterId[]> _holders = new(StringComparer.Ordinal);

    /// <summary>
    /// The node the character at <paramref name="slot"/> holds at <paramref name="site"/>: its own, else the one <see cref="FurnitureNodes.Pick"/>
    /// takes of those no other operator holds and its faction may use, held from now on when <paramref name="claim"/> (serial phases only); -1
    /// when none is left. <paramref name="nodes"/> are the machine's use nodes in its own frame.
    /// </summary>
    public int Hold(World world, int slot, BuildSite site, Vector3[] nodes, FurnitureUse? use, bool claim)
    {
        var table = world.Characters;
        var me = new CharacterId(slot, table.Next[slot].Generation);
        var holders = HoldersOf(site.Id, nodes.Length);
        if (holders is not null && holders.AsSpan().IndexOf(me) is var own and >= 0) return own;

        int pick = PickFree(world, slot, site, nodes, use, holders);
        if (pick < 0 || !claim) return pick;

        if (holders is null)
        {
            holders = new CharacterId[nodes.Length];
            holders.AsSpan().Fill(CharacterId.None);
            _holders[site.Id] = holders;
        }

        holders[pick] = me;
        return pick;
    }

    /// <summary>
    /// Lets go of the node the character at <paramref name="slot"/> holds at <paramref name="siteId"/>, if any (serial phases only).
    /// </summary>
    public void Release(World world, int slot, string siteId)
    {
        if (!_holders.TryGetValue(siteId, out var holders)) return;

        int own = holders.AsSpan().IndexOf(new CharacterId(slot, world.Characters.Next[slot].Generation));
        if (own >= 0) holders[own] = CharacterId.None;
    }

    /// <summary>
    /// Forgets a machine's holders (its site is gone).
    /// </summary>
    public void Forget(string siteId) => _holders.Remove(siteId);

    /// <summary>
    /// The machine's holders that still run the operate task on it, with their node, into <paramref name="into"/> (cleared first).
    /// </summary>
    public void HoldersAt(World world, string siteId, List<(int Slot, int Node)> into)
    {
        into.Clear();
        if (!_holders.TryGetValue(siteId, out var holders)) return;

        for (int i = 0; i < holders.Length; i++)
            if (Holds(world.Characters, holders[i], siteId, out int slot)) into.Add((slot, i));
    }

    /// <summary>
    /// A node's place in the world.
    /// </summary>
    internal static Vector3 Place(BuildSite site, Vector3 node) => site.Position + Vector3.Transform(node, site.Rotation);

    /// <summary>
    /// The machine's holders when their count still matches its nodes; null when none has been held.
    /// </summary>
    CharacterId[]? HoldersOf(string siteId, int nodes) =>
        _holders.TryGetValue(siteId, out var holders) && holders.Length == nodes ? holders : null;

    /// <summary>
    /// The node the character takes of those no live holder has and its faction may use: the one it stands on, else the one
    /// <see cref="FurnitureNodes.Pick"/> takes.
    /// </summary>
    static int PickFree(World world, int slot, BuildSite site, Vector3[] nodes, FurnitureUse? use, CharacterId[]? holders)
    {
        var table = world.Characters;
        var from = table.Next[slot].Position;
        int faction = table.Cold(slot)?.Faction ?? -1;
        Span<float> distance = nodes.Length <= StackNodes ? stackalloc float[nodes.Length] : new float[nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            bool taken = holders is not null && Holds(table, holders[i], site.Id, out _);
            distance[i] = taken || !FurnitureNodes.Lets(use, i, faction, site.Owner)
                ? float.PositiveInfinity
                : Vector3.DistanceSquared(Place(site, nodes[i]), from);
        }

        for (int i = 0; i < nodes.Length; i++)
            if (float.IsFinite(distance[i]) && FlatSq(Place(site, nodes[i]) - from) < OnNodeSq) return i;

        return FurnitureNodes.Pick(use, distance);
    }

    /// <summary>
    /// The squared length of <paramref name="v"/> on X/Z: an operator stands on the floor under its node.
    /// </summary>
    static float FlatSq(Vector3 v) => v.X * v.X + v.Z * v.Z;

    /// <summary>
    /// Whether <paramref name="id"/> is alive and runs the operate task on <paramref name="siteId"/>.
    /// </summary>
    static bool Holds(CharacterTable table, CharacterId id, string siteId, out int slot)
    {
        slot = -1;
        if (id.IsNone || !table.TryResolveNext(id, out slot)) return false;

        return table.Next[slot].Task == (byte)CharacterTask.Operate && table.Cold(slot)?.OperateSite == siteId;
    }
}
