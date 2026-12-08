using System.Runtime.CompilerServices;
using Meitou.Data;
using Meitou.Data.Fcs;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Which beds lend use nodes to a copy of themselves that lost them (<see cref="World.BedNodeFix"/>, docs/optional-fixes.md "Beds without use nodes",
/// #2129). A bed building with no <c>Node Use</c> instance is lain in at its position marker, which for the base <c>Bed</c>'s mattress is its origin,
/// 11.8 to the side of where <c>sleepinbed</c> holds the pelvis, so the sleeper lies across the foot. A mod's copy of <c>Bed</c> (Town Furniture
/// Variety's <c>Bed (lived-in, ...)</c> swaps) keeps the mattress part and the clip but not the node instances. The donor is the bed that lists the same
/// first part, the mattress, plays the same clip and has nodes; Old Bed, Camp Bed and Fish Bed have no such bed, so they keep the zero-node rule.
/// </summary>
static class BedNodeDonors
{
    /// <summary>
    /// The donors of each database, built on first use.
    /// </summary>
    static readonly ConditionalWeakTable<GameDatabase, Dictionary<(string Part, string Clip), UseNode[]>> Index = [];

    /// <summary>
    /// The nodes the bed <paramref name="bed"/> (which has none of its own) may lie its sleeper at: its donor's, placed by the bed's own
    /// <c>scale</c>. Null when it has no mattress part or clip, or no bed shares both with one that has nodes.
    /// </summary>
    public static UseNode[]? For(GameDatabase db, GameRecord bed)
    {
        if (MattressKey(db, bed) is not { } key) return null;

        var donors = Index.GetValue(db, Build);
        return donors.TryGetValue(key, out var raw) ? FixtureRegistry.Scaled(raw, FixtureRegistry.ScaleOf(bed)) : null;
    }

    /// <summary>
    /// Every bed with use nodes keyed by its mattress part and clip; of several with the same key the lowest record id lends its nodes, as the
    /// record dictionary's order is not one to rely on.
    /// </summary>
    static Dictionary<(string Part, string Clip), UseNode[]> Build(GameDatabase db)
    {
        var donors = new Dictionary<(string Part, string Clip), (string Id, UseNode[] Nodes)>();
        foreach (var building in db.OfType(FcsRecordType.Building))
        {
            if (MattressKey(db, building) is not { } key || FixtureRegistry.UnscaledUseNodes(db, building) is not { } nodes) continue;
            if (donors.TryGetValue(key, out var held) && string.CompareOrdinal(held.Id, building.StringId) <= 0) continue;

            donors[key] = (building.StringId, nodes);
        }

        return donors.ToDictionary(d => d.Key, d => d.Value.Nodes);
    }

    /// <summary>
    /// A bed's mattress part (the first part it lists) and its clip; null for a building that is no bed or lists no part or clip.
    /// </summary>
    static (string Part, string Clip)? MattressKey(GameDatabase db, GameRecord building)
    {
        if (FixtureRegistry.BedFunctionOf(db, building) is not { } function) return null;
        if (building.GetReferences("parts") is not [var first, ..] || FixtureRegistry.BedClip(db, function) is not { } clip) return null;

        return (first.TargetStringId, clip);
    }
}
