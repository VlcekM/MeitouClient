using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Reconciles the player's finished buildings in the doors phase. Releases occupants and retires old fixtures in fixture order,
/// then registers replacements in site order. A dismantled machine keeps its cage or safe while broken.
/// </summary>
internal sealed class PlayerBuildingFixtures
{
    /// <summary>
    /// The latest building revision seen in this world.
    /// </summary>
    (BuildingRegistry? Registry, long Revision) _seen;

    /// <summary>
    /// Which data defined the doors, beds and locks at the last sync.
    /// </summary>
    (PopulationData? Data, int Version) _source;

    /// <summary>
    /// The sites to consider, including those removed since the previous sync.
    /// </summary>
    readonly SiteChanges _changes = new();

    /// <summary>
    /// The first fixture registration change this pass has yet to see.
    /// </summary>
    long _fixtureCursor;

    /// <summary>
    /// Extra sites to recheck at each revision. An incomplete site's machine may have broken or been repaired independently,
    /// and an unstowed carried building with fixtures loses them before being registered again.
    /// </summary>
    readonly HashSet<string> _retry = new(StringComparer.Ordinal);

    /// <summary>
    /// Buildings with existing fixtures that might have to be removed, in registration order.
    /// </summary>
    readonly List<(long Order, string Id)> _previous = [];

    /// <summary>
    /// An upgraded or downgraded building takes the old doors' state by door index.
    /// </summary>
    readonly Dictionary<string, Fixture[]> _carried = new(StringComparer.Ordinal);

    /// <summary>
    /// Door state saved while a standing building is hibernated off-map, restored on wake.
    /// </summary>
    readonly Dictionary<string, Fixture[]> _hibernated = new(StringComparer.Ordinal);

    /// <summary>
    /// Reconcile at the same structural revisions as the host. A progress-only touch need not revisit a standing building.
    /// </summary>
    internal void Sync(World world)
    {
        var reg = world.Buildings;
        if (_seen == (reg, reg.Revision)) return;

        if (_seen.Registry != reg) _hibernated.Clear();
        _seen = (reg, reg.Revision);

        var data = world.SystemOf<PopulationSystem>()?.Data;
        var source = (data, data?.Db.Version ?? 0);
        bool fixtures = world.Fixtures.BuildingChanges.Read(ref _fixtureCursor, _retry);
        bool patch = _changes.Read(reg, _retry) && fixtures && _source == source;
        _source = source;
        _retry.Clear();

        Retire(world, data, patch);
        if (data is not null) Register(world, data, patch ? _changes.Sites : reg.All);

        _carried.Clear();
        _fixtureCursor = world.Fixtures.BuildingChanges.Next;
    }

    /// <summary>
    /// Select candidates before unregistering any of them, since removals mutate the source list.
    /// </summary>
    void Retire(World world, PopulationData? data, bool patch)
    {
        var fixtures = world.Fixtures;
        _previous.Clear();
        IEnumerable<string> ids = patch ? _changes.Ids : fixtures.Buildings;
        foreach (var id in ids)
        {
            if (fixtures.OfBuilding(id) is [{ Site: -1, Nest: false, Wild: < 0 } first, ..])
                _previous.Add((first.BuildingOrder, id));
        }

        if (patch && _previous.Count > 1) _previous.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        foreach (var (_, id) in _previous) RetireBuilding(world, data, id);

        if (_hibernated.Count == 0) return;

        foreach (var id in _hibernated.Keys.ToArray())
            if (world.Buildings.Find(id) is not { Destroyed: false }) _hibernated.Remove(id);
    }

    /// <summary>
    /// A carrier has no doors meanwhile. A doorless building stowed in a carrier keeps its fixtures (a bed is still lain in on a closed floor,
    /// the mod moves the fixtures with <see cref="FixtureRegistry.RelocateBuilding"/>).
    /// </summary>
    void RetireBuilding(World world, PopulationData? data, string id)
    {
        var fixtures = world.Fixtures;
        var list = fixtures.OfBuilding(id);
        var site = world.Buildings.Find(id);
        bool kept = site is { Hibernated: false, Stowed: false, Carried: null }
            || site is { Hibernated: false, Stowed: true } && fixtures.Doorless(data, site);
        if (kept && site is { Destroyed: false } && Standing(world, site) && list[0].HostRecordId == site.Record) return;

        if (site is { Destroyed: false, Upgrading: true } or { Destroyed: false, Complete: true })
        {
            if (site.Hibernated) _hibernated[id] = [.. list];
            else _carried[id] = [.. list];
        }
        else fixtures.LetAllOut(world, id);

        fixtures.Unregister(world, id);
    }

    /// <summary>
    /// Carry doors only after registering a replacement, preserving the existing order of bed bindings.
    /// </summary>
    void Register(World world, PopulationData data, IReadOnlyList<BuildSite> sites)
    {
        var fixtures = world.Fixtures;
        foreach (var site in sites)
        {
            if (site.Destroyed || site.Hibernated) continue;
            if (!site.Complete && !site.Upgrading) _retry.Add(site.Id);
            if (!Standing(world, site) || site.Stowed && !fixtures.Doorless(data, site)) continue;

            fixtures.RegisterPlayerBuilding(world, data, site);
            if (site.Carried is not null && !site.Stowed && fixtures.OfBuilding(site.Id).Count > 0) _retry.Add(site.Id);

            if (_carried.Remove(site.Id, out var old)) fixtures.CarryDoors(site.Id, old);
            else if (_hibernated.Remove(site.Id, out var saved)) fixtures.CarryDoors(site.Id, saved);
        }
    }

    /// <summary>
    /// A machine being dismantled keeps its lock (docs/game/buildings-production.md "Broken machines").
    /// </summary>
    static bool Standing(World world, BuildSite site) => site.Complete || site.Upgrading || world.Machines.Find(site.Id)?.Broken == true;
}
