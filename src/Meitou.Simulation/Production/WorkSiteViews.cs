using System.Numerics;

namespace Meitou.Simulation.Production;

/// <summary>
/// What a work site is (<see cref="WorkSiteSnapshot.Kind"/>); room for more kinds.
/// </summary>
public enum WorkSiteKind : byte
{
    /// <summary>
    /// A player-built building or machine (also in <see cref="WorldSnapshot.Buildings"/>).
    /// </summary>
    Building,
    /// <summary>
    /// A natural resource node: a rock of the terrain mined in place.
    /// </summary>
    ResourceNode,
    /// <summary>
    /// A town building's machine the player's characters work (a town work site).
    /// </summary>
    TownMachine,
    /// <summary>
    /// A town's training dummy.
    /// </summary>
    TrainingDummy,
    /// <summary>
    /// A town's seat or workstation.
    /// </summary>
    Seat,
}

/// <summary>
/// A site a job of the player's characters names (<see cref="WorldSnapshot.WorkSites"/>): its id as the jobs and commands name it, its BUILDING
/// record, its name, its kind, its owning faction (-1 none) and its position.
/// </summary>
public sealed record WorkSiteSnapshot(string Id, string Record, string Name, WorkSiteKind Kind, int Owner, Vector3 Position);

/// <summary>
/// The work sites of the player's jobs (<see cref="ProductionSystem.WorkSitesView"/>): the last list is handed out again while the sites are the
/// same, so a reader keyed on its reference does not lay it out again every frame.
/// </summary>
sealed class WorkSiteViews
{
    /// <summary>
    /// The list last handed out; never changed once published.
    /// </summary>
    WorkSiteSnapshot[] _published = [];

    /// <summary>
    /// The ids <see cref="_published"/> was last made of and the tick it was looked at on: a server keeps it for <see cref="ServerKeepTicks"/>
    /// while the jobs name the same sites.
    /// </summary>
    readonly List<string> _lookedUp = [];

    /// <summary>
    /// The tick of the last look at every site; -1 before.
    /// </summary>
    long _lookedAt = -1;

    /// <summary>
    /// The ticks a server's list stands while its ids are the same.
    /// </summary>
    const int ServerKeepTicks = 6;

    /// <summary>
    /// Scratch buffer for <see cref="Of"/> so unchanged publishes allocate nothing.
    /// </summary>
    readonly List<WorkSiteSnapshot> _scratch = [];

    /// <summary>
    /// The snapshot of each of <paramref name="ids"/> <paramref name="resolve"/> finds, in order: the last list while every site is the same.
    /// </summary>
    public IReadOnlyList<WorkSiteSnapshot> Of(World world, List<string> ids, Func<string, WorkSiteSnapshot?> resolve)
    {
        if (Stands(world, ids)) return _published;

        _lookedAt = world.Tick;
        _lookedUp.Clear();
        _lookedUp.AddRange(ids);
        _scratch.Clear();
        foreach (var id in ids)
            if (resolve(id) is { } site) _scratch.Add(site);

        if (_scratch.Count == _published.Length)
        {
            bool same = true;
            for (int i = 0; i < _scratch.Count; i++)
                if (_scratch[i] != _published[i]) { same = false; break; }
            if (same) return _published;
        }

        _published = [.. _scratch];
        return _published;
    }

    /// <summary>
    /// Whether a server hands out the last list again without a look at the sites <paramref name="ids"/> name.
    /// </summary>
    bool Stands(World world, List<string> ids) =>
        world.Settings.Server is not null && !world.RepeatedPublish && _lookedAt >= 0 && world.Tick - _lookedAt < ServerKeepTicks
        && ids.SequenceEqual(_lookedUp);

    /// <summary>
    /// Scratch site-id list and dedup set for <see cref="JobSiteIds(World)"/> so publishes do not allocate per tick.
    /// </summary>
    readonly List<string> _idScratch = [];

    /// <summary>
    /// Scratch dedup set paired with <see cref="_idScratch"/>.
    /// </summary>
    readonly HashSet<string> _seenScratch = new(StringComparer.Ordinal);

    /// <summary>
    /// Collects the site ids the living player characters' jobs name into <see cref="_idScratch"/>, once each, in slot and job order.
    /// </summary>
    public List<string> GatherJobSiteIds(World world)
    {
        _idScratch.Clear();
        _seenScratch.Clear();
        CollectJobSiteIds(world, _idScratch, _seenScratch);
        return _idScratch;
    }

    /// <summary>
    /// The site ids the living player characters' jobs name, once each, in slot and job order.
    /// </summary>
    public static List<string> JobSiteIds(World world)
    {
        var ids = new List<string>();
        CollectJobSiteIds(world, ids, new HashSet<string>(StringComparer.Ordinal));
        return ids;
    }

    /// <summary>
    /// Populates <paramref name="ids"/> with unique job site ids from living player characters.
    /// </summary>
    static void CollectJobSiteIds(World world, List<string> ids, HashSet<string> seen)
    {
        var table = world.Characters;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (!table.Previous[slot].Alive || table.Cold(slot) is not { IsPlayer: true, Jobs.Count: > 0 } cold)
                continue;

            foreach (var job in cold.Jobs)
                if (job.Site is { } id && seen.Add(id)) ids.Add(id);
        }
    }

    /// <summary>
    /// What kind of site <paramref name="id"/> is.
    /// </summary>
    public static WorkSiteKind KindOf(World world, string id)
    {
        if (world.Buildings.Find(id) is not null) return WorkSiteKind.Building;
        if (ProductionSystem.IsNatural(id)) return WorkSiteKind.ResourceNode;
        if (ProductionSystem.IsTownWork(id)) return WorkSiteKind.TownMachine;
        return Locks.FixtureRegistry.IsDummy(id) ? WorkSiteKind.TrainingDummy : WorkSiteKind.Seat;
    }
}
