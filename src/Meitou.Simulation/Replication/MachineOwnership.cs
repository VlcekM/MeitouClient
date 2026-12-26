using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Whose the machines of a publish are and whom their owners let use them, as places in its shared list
/// (<see cref="ReplicationParts.PublicMachines"/>) by group: a faction asks each owner's rule once, not once a machine. Never changed once made.
/// </summary>
/// <param name="ByOwner">The places of each owner faction's machines, ascending.</param>
/// <param name="Open">The machines whose <see cref="Construction.BuildSite.UseAccess"/> is not <see cref="AccessTier.Private"/>.</param>
internal sealed record MachineOwnership(IReadOnlyDictionary<int, int[]> ByOwner, IReadOnlyList<MachineOwnership.OpenGroup> Open)
{
    /// <summary>
    /// The places, ascending, of the machines <paramref name="Owner"/> opened to <paramref name="Tier"/>.
    /// </summary>
    internal readonly record struct OpenGroup(int Owner, AccessTier Tier, int[] Places);

    /// <summary>
    /// Groups the machines whose owners are <paramref name="owners"/> and whose tiers are <paramref name="tiers"/>, both by place.
    /// </summary>
    public static MachineOwnership Of(int[] owners, AccessTier[] tiers)
    {
        var byOwner = new Dictionary<int, List<int>>();
        var open = new Dictionary<(int Owner, AccessTier Tier), List<int>>();
        for (int i = 0; i < owners.Length; i++)
        {
            Add(byOwner, owners[i], i);
            if (tiers[i] != AccessTier.Private) Add(open, (owners[i], tiers[i]), i);
        }

        return new MachineOwnership(byOwner.ToDictionary(static g => g.Key, static g => g.Value.ToArray()),
            [.. open.Select(static g => new OpenGroup(g.Key.Owner, g.Key.Tier, [.. g.Value]))]);
    }

    /// <summary>
    /// Puts place <paramref name="i"/> into the group of <paramref name="key"/>.
    /// </summary>
    static void Add<TKey>(Dictionary<TKey, List<int>> groups, TKey key, int i) where TKey : notnull
    {
        if (!groups.TryGetValue(key, out var places)) groups[key] = places = [];

        places.Add(i);
    }
}
