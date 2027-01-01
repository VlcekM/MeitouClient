using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// The benches' craft options as the host shows them (<see cref="ProductionSystem.CraftsView"/>, docs/simulation.md "Snapshots"): one option list
/// per bench record, shared by every bench of that record and kept until research unlocks change; the site map holds the stations the faction lists
/// (<see cref="CraftStationViews"/>) and is made again only when those or the unlocks changed, so a bench of another town or clan costs nothing.
/// Exact: an option reads only its bench record (its options, tech level and inputs), the static game data and the unlocks. One cache per human
/// faction: the unlocks are its research's.
/// </summary>
sealed class CraftOptionsCache(Func<World, ResearchState, Machine, IReadOnlyList<CraftOptionView>> build)
{
    /// <summary>
    /// The site map last published (null: made again).
    /// </summary>
    IReadOnlyDictionary<string, IReadOnlyList<CraftOptionView>>? _published;

    /// <summary>
    /// The shown text revision (<see cref="ShownText.Revision"/>) the option lists were made at: their names are made again when a mod's text
    /// changes.
    /// </summary>
    int _shownRevision;

    /// <summary>
    /// The crafting machines <see cref="_published"/> was made from, in the stations' order. A machine's site, record and bench state are fixed when
    /// it is made, so a bench added, dropped or replaced (an upgrade to another record) shows as a different machine here.
    /// </summary>
    Machine?[] _benches = [];

    /// <summary>
    /// The stations, registry and structural revision last checked against <see cref="_benches"/>. Other machines can change without altering the
    /// site map.
    /// </summary>
    (IReadOnlyList<CraftStationView>? Stations, MachineRegistry? Registry, long Revision) _checked;

    /// <summary>
    /// The unlocked crafts the option lists were made with. Research replaces the set whenever its unlocks change (<c>ResearchState.Refresh</c>: a
    /// completion, a load) and never changes a set in place, so the same set means the same unlocks.
    /// </summary>
    IReadOnlySet<(CraftKind, string)>? _unlocked;

    /// <summary>
    /// The option list of each bench record, made with <see cref="_unlocked"/>; by reference, as the records are shared by every machine of their
    /// building (<see cref="ProductionSystem.Data"/>).
    /// </summary>
    readonly Dictionary<MachineData, IReadOnlyList<CraftOptionView>> _lists = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The options of each of <paramref name="stations"/> by site (an empty list for a bench record without crafts).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<CraftOptionView>> Of(World world, ResearchState research, IReadOnlyList<CraftStationView> stations)
    {
        Sync(research);
        var current = (stations, world.Machines, world.Machines.Revision);
        if (_published is not null && (_checked == current || SameBenches(world, stations)))
        {
            _checked = current;
            return _published;
        }

        if (_benches.Length != stations.Count) _benches = new Machine?[stations.Count];

        var map = new Dictionary<string, IReadOnlyList<CraftOptionView>>(stations.Count, StringComparer.Ordinal);
        for (int i = 0; i < stations.Count; i++)
        {
            var machine = world.Machines.Find(stations[i].Site);
            _benches[i] = machine;
            if (machine is not null) map[machine.Site] = ListOf(world, research, machine);
        }

        _checked = current;
        return _published = map;
    }

    /// <summary>
    /// The options of the machine of site <paramref name="site"/> (empty: no crafting bench there).
    /// </summary>
    public IReadOnlyList<CraftOptionView> Of(World world, ResearchState research, string site)
    {
        Sync(research);
        return world.Machines.Find(site) is { } m ? ListOf(world, research, m) : [];
    }

    /// <summary>
    /// Drops the option lists and the site map when the unlocks are not the ones they were made with, or the shown text changed (their names are
    /// shown text).
    /// </summary>
    void Sync(ResearchState research)
    {
        if (ReferenceEquals(_unlocked, research.UnlockedCrafts) && _shownRevision == ShownText.Revision) return;

        _unlocked = research.UnlockedCrafts;
        _shownRevision = ShownText.Revision;
        _lists.Clear();
        _published = null;
    }

    /// <summary>
    /// Whether the machines of <paramref name="stations"/> are still <see cref="_benches"/>, the same machines in the same order.
    /// </summary>
    bool SameBenches(World world, IReadOnlyList<CraftStationView> stations)
    {
        if (stations.Count != _benches.Length) return false;

        for (int i = 0; i < _benches.Length; i++)
            if (!ReferenceEquals(world.Machines.Find(stations[i].Site), _benches[i])) return false;

        return true;
    }

    /// <summary>
    /// The option list of the machine's record, made on first use since the unlocks last changed.
    /// </summary>
    IReadOnlyList<CraftOptionView> ListOf(World world, ResearchState research, Machine m)
    {
        if (m.Data.Craft is null) return [];
        if (_lists.TryGetValue(m.Data, out var list)) return list;
        return _lists[m.Data] = build(world, research, m);
    }
}
