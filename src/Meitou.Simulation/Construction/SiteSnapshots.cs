using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The published snapshots of a <see cref="BuildingRegistry"/>'s sites (<see cref="BuildingRegistry.Published"/>): looked at again only when the
/// registry's <see cref="BuildingRegistry.Version"/> moved; then a site keeps its last snapshot while all it shows (<see cref="Shown"/> and its
/// materials) is as then, and the last list is handed out again while every site kept its snapshot in the same order. A snapshot or list once
/// handed out is never changed. Serial phases (the publish).
/// </summary>
internal sealed class SiteSnapshots
{
    /// <summary>
    /// What a site's snapshot shows besides its id and materials: the snapshot is made from it alone, so equal values make an equal snapshot.
    /// </summary>
    readonly record struct Shown(string Record, Vector3 Position, Quaternion Rotation, int Floor, string? Parent, int Owner, float Progress,
        float Target, bool Complete, bool Paused, bool Dismantling, string? WallParent, bool Public, bool Outside, int Town, string? TownName,
        string? TownRecord, BuildingPlacement? LevelPlacement, bool Destroyed, string Name, string? CustomName, bool TownBuilt, bool PublicUse,
        Data.Gameplay.AccessTier EntryAccess, Data.Gameplay.AccessTier UseAccess, Data.Gameplay.AccessTier TradeAccess,
        Carriers.CarrierId? Carrier, Vector3 CarriedAt, Quaternion CarriedTurn, bool Stowed, bool Hibernated, long ExpiryUnixSeconds,
        double ExpiryGameHours);

    /// <summary>
    /// The list last handed out.
    /// </summary>
    IReadOnlyList<BuildingSnapshot> _list = [];

    /// <summary>
    /// The registry's <see cref="BuildingRegistry.Version"/> <see cref="_list"/> was made at (-1: never).
    /// </summary>
    long _version = -1;

    /// <summary>
    /// Each site's last snapshot and what it showed, by site.
    /// </summary>
    readonly Dictionary<BuildSite, (Shown Shown, BuildingSnapshot Snapshot)> _kept = [];

    /// <summary>
    /// The snapshots of the sites this look, in their order, before they become a list (never handed out).
    /// </summary>
    BuildingSnapshot?[] _scratch = [];

    /// <summary>
    /// The sites one worker job compares (<see cref="FindKept"/>).
    /// </summary>
    const int Block = 256;

    /// <summary>
    /// The snapshots of every site of <paramref name="registry"/>: the last list while its version did not move or no site shows anything else.
    /// </summary>
    internal IReadOnlyList<BuildingSnapshot> Of(World world, BuildingRegistry registry)
    {
        if (_version == registry.Version) return _list;

        _version = registry.Version;
        var sites = registry.All;
        if (_scratch.Length < sites.Count) _scratch = new BuildingSnapshot?[sites.Count];

        FindKept(world, registry, sites);
        bool same = sites.Count == _list.Count;
        for (int i = 0; i < sites.Count; i++)
        {
            _scratch[i] ??= Remade(registry, sites[i]);
            same = same && ReferenceEquals(_scratch[i], _list[i]);
        }

        if (_kept.Count > sites.Count) DropGone(registry);
        if (!same) _list = _scratch.AsSpan(0, sites.Count).ToArray()!;
        Array.Clear(_scratch);

        return _list;
    }

    /// <summary>
    /// Puts into <see cref="_scratch"/> the last snapshot of each site that still shows the same (null: it has to be made again), on the workers:
    /// each job reads the sites and <see cref="_kept"/> and writes its own places alone.
    /// </summary>
    void FindKept(World world, BuildingRegistry registry, IReadOnlyList<BuildSite> sites)
    {
        world.ParallelFor((sites.Count + Block - 1) / Block, parallelFrom: 2, job =>
        {
            int end = Math.Min((job + 1) * Block, sites.Count);
            for (int i = job * Block; i < end; i++) _scratch[i] = KeptOf(registry, sites[i]);
        });
    }

    /// <summary>
    /// The last snapshot of <paramref name="site"/> while it shows the same; else null.
    /// </summary>
    BuildingSnapshot? KeptOf(BuildingRegistry registry, BuildSite site)
    {
        if (!_kept.TryGetValue(site, out var last) || last.Shown != ShownOf(registry, site)) return null;

        return SameMaterials(last.Snapshot.Materials, site.Materials) ? last.Snapshot : null;
    }

    /// <summary>
    /// A new snapshot of <paramref name="site"/>, kept for the next look.
    /// </summary>
    BuildingSnapshot Remade(BuildingRegistry registry, BuildSite site)
    {
        var shown = ShownOf(registry, site);
        var snapshot = Make(site.Id, shown, [.. site.Materials.Select(ViewOf)]);
        _kept[site] = (shown, snapshot);

        return snapshot;
    }

    /// <summary>
    /// What <paramref name="s"/> shows now; its town is its <see cref="BuildingRegistry.TownRoot"/>'s.
    /// </summary>
    static Shown ShownOf(BuildingRegistry registry, BuildSite s)
    {
        var root = registry.TownRoot(s);
        var carried = s.Carried;

        return new Shown(s.Record, s.Position, s.Rotation, s.Floor, s.Parent, s.Owner, s.Progress, s.Target, s.Complete, s.Paused, s.Dismantling,
            s.WallParent, s.Public, s.Outside, root.Town, registry.TownNameOf(root), root.LevelTown?.Id, s.LevelPlacement, s.Destroyed, s.Name,
            s.CustomName, s.TownBuilt, s.PublicUse, s.EntryAccess, s.UseAccess, s.TradeAccess, carried?.Carrier, carried?.Local ?? default,
            carried?.Turn ?? Quaternion.Identity, s.Stowed, s.Hibernated, s.ExpiryUnixSeconds, s.ExpiryGameHours);
    }

    /// <summary>
    /// The snapshot of the site <paramref name="id"/> showing <paramref name="s"/> and <paramref name="materials"/>.
    /// </summary>
    static BuildingSnapshot Make(string id, in Shown s, MaterialView[] materials) =>
        new(id, s.Record, s.Position, s.Rotation, s.Floor, s.Parent, s.Owner, s.Progress, s.Target, materials, s.Complete, s.Paused)
        {
            Dismantling = s.Dismantling,
            WallParent = s.WallParent,
            Public = s.Public,
            Outside = s.Outside,
            Town = s.Town,
            TownName = s.TownName,
            TownRecord = s.TownRecord,
            LevelPlacement = s.LevelPlacement,
            Destroyed = s.Destroyed,
            Name = s.Name,
            CustomName = s.CustomName,
            TownBuilt = s.TownBuilt,
            PublicUse = s.PublicUse,
            EntryAccess = s.EntryAccess,
            UseAccess = s.UseAccess,
            TradeAccess = s.TradeAccess,
            Carrier = s.Carrier,
            CarriedAt = s.CarriedAt,
            CarriedTurn = s.CarriedTurn,
            Stowed = s.Stowed,
            Hibernated = s.Hibernated,
            ExpiryUnixSeconds = s.ExpiryUnixSeconds,
            ExpiryGameHours = s.ExpiryGameHours,
        };

    /// <summary>
    /// A material entry as a snapshot shows it.
    /// </summary>
    static MaterialView ViewOf(MaterialSlot m) => new(m.Item, m.Required, m.Delivered);

    /// <summary>
    /// Whether <paramref name="shown"/> shows <paramref name="slots"/> as they are now.
    /// </summary>
    static bool SameMaterials(IReadOnlyList<MaterialView> shown, MaterialSlot[] slots)
    {
        if (shown.Count != slots.Length) return false;

        for (int i = 0; i < slots.Length; i++)
        {
            if (shown[i] != ViewOf(slots[i])) return false;
        }

        return true;
    }

    /// <summary>
    /// Forgets the snapshots of the sites no longer in <paramref name="registry"/>.
    /// </summary>
    void DropGone(BuildingRegistry registry)
    {
        // A dictionary's Remove leaves its enumerators valid (.NET Core 3.0 on).
        foreach (var site in _kept.Keys)
        {
            if (!ReferenceEquals(registry.Find(site.Id), site)) _kept.Remove(site);
        }
    }
}
